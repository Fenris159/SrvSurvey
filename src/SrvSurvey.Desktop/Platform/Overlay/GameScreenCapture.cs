using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.Platform.Overlay;

public interface IGameScreenCapture : IDisposable
{
    bool IsAvailable { get; }

    string? UnavailableReason { get; }

    CapturedPixelBuffer Capture(PixelRect bounds);

    CapturedPixelBuffer Capture(PixelRect bounds, PixelRect sourceBounds) => Capture(bounds);
}

public sealed class CapturedPixelBuffer : IFssPixelSource
{
    private readonly byte[] bgraPixels;

    public CapturedPixelBuffer(int width, int height, byte[] bgraPixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        ArgumentNullException.ThrowIfNull(bgraPixels);
        int expectedLength = checked(width * height * 4);
        if (bgraPixels.Length != expectedLength)
        {
            throw new ArgumentException("The BGRA buffer length does not match its dimensions.", nameof(bgraPixels));
        }

        Width = width;
        Height = height;
        this.bgraPixels = bgraPixels;
    }

    public int Width { get; }

    public int Height { get; }

    public ReadOnlyMemory<byte> BgraPixels => bgraPixels;

    public FssRgbPixel GetPixel(int x, int y)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
        {
            throw new ArgumentOutOfRangeException(nameof(x), "The pixel is outside the captured image.");
        }

        int offset = checked(((y * Width) + x) * 4);
        return new FssRgbPixel(bgraPixels[offset + 2], bgraPixels[offset + 1], bgraPixels[offset]);
    }
}

[Flags]
public enum WaylandCaptureFeatures
{
    None = 0,
    FssTuning = 1,
    FirstFootfall = 2,
    SurfaceMiningRig = 4,
}

public static class GameScreenCapture
{
    private static int waylandPortalEnabled;
    private static int waylandPortalFeatures;

    internal const string WaylandPortalDisabledReason =
        "Wayland screen capture is turned off in Settings → Application.";

    internal static event Action<bool>? WaylandPortalEnabledChanged;

    internal static event Action? WaylandPortalFeaturesChanged;

    internal static bool WaylandPortalEnabled
    {
        get => Volatile.Read(ref waylandPortalEnabled) == 1;
        set
        {
            int enabled = value ? 1 : 0;
            if (Interlocked.Exchange(ref waylandPortalEnabled, enabled) == enabled)
            {
                return;
            }

            WaylandPortalEnabledChanged?.Invoke(value);
        }
    }

    internal static WaylandCaptureFeatures WaylandPortalFeatures
    {
        get => (WaylandCaptureFeatures)Volatile.Read(ref waylandPortalFeatures);
        set
        {
            int features = (int)value;
            if (Interlocked.Exchange(ref waylandPortalFeatures, features) == features)
            {
                return;
            }

            WaylandPortalFeaturesChanged?.Invoke();
        }
    }

    public static IGameScreenCapture CreateCurrent(
        bool enableWaylandPortalFallback = false,
        Func<CancellationToken, Task<bool>>? confirmWaylandScreenShare = null,
        Action<string>? log = null,
        string capturePurpose = "game-screen detection",
        WaylandCaptureFeatures waylandFeature = WaylandCaptureFeatures.None
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(capturePurpose);
        if (OperatingSystem.IsWindows())
        {
            return new WindowsGameScreenCapture();
        }

        var capabilities = OverlayPlatformCapabilities.DetectCurrent();
        if (capabilities.UsesX11Compatibility)
        {
            IGameScreenCapture x11Capture = capabilities.UsesGamescopeExternalOverlay
                ? new UnavailableGameScreenCapture(
                    "Gamescope separates the game display from the overlay canvas. X11 screen-based detection is unavailable in this session."
                )
                : X11GameScreenCapture.TryCreate()
                    ?? new UnavailableGameScreenCapture("X11 screen capture could not connect to the display.");
            IGameScreenCapture capture =
                enableWaylandPortalFallback && OperatingSystem.IsLinux() && IsWaylandSession()
                    ? new FallbackGameScreenCapture(
                        x11Capture,
                        CreateGatedWaylandPortalCapture(confirmWaylandScreenShare, log, capturePurpose, waylandFeature),
                        log,
                        capturePurpose,
                        () => IsWaylandPortalAllowed(waylandFeature),
                        () => GetWaylandPortalDisabledReason(waylandFeature, capturePurpose)
                    )
                    : x11Capture;
            return OperatingSystem.IsLinux()
                ? new BackoffGameScreenCapture(capture, log: log, capturePurpose: capturePurpose)
                : capture;
        }

        if (enableWaylandPortalFallback && OperatingSystem.IsLinux() && IsWaylandSession())
        {
            return new BackoffGameScreenCapture(
                CreateGatedWaylandPortalCapture(confirmWaylandScreenShare, log, capturePurpose, waylandFeature),
                log: log,
                capturePurpose: capturePurpose
            );
        }

        return new UnavailableGameScreenCapture(
            OperatingSystem.IsLinux()
                ? "FSS tuning detection requires an X11 session; direct " + "screen capture is unavailable on Wayland."
                : "FSS tuning detection is not supported on this platform."
        );
    }

    internal static bool IsWaylandSession() =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
        || string.Equals(
            Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"),
            "wayland",
            StringComparison.OrdinalIgnoreCase
        );

    internal static bool IsRecoverableFailure(Exception exception) =>
        exception
            is Win32Exception
                or ExternalException
                or IOException
                or InvalidDataException
                or InvalidOperationException
                or NotSupportedException;

    internal static bool ShouldShowWaylandSelectionGuidance(uint portalVersion, string? restoreToken) =>
        portalVersion < 4 || string.IsNullOrWhiteSpace(restoreToken);

    internal static bool IsWaylandPortalAllowed(WaylandCaptureFeatures feature) =>
        WaylandPortalEnabled && (feature == WaylandCaptureFeatures.None || WaylandPortalFeatures.HasFlag(feature));

    internal static string GetWaylandPortalDisabledReason(WaylandCaptureFeatures feature, string capturePurpose) =>
        WaylandPortalEnabled && feature != WaylandCaptureFeatures.None && !WaylandPortalFeatures.HasFlag(feature)
            ? $"Wayland screen capture for {LocalizationCatalog.TranslateLabel(capturePurpose)} is turned off in Settings → Application."
            : WaylandPortalDisabledReason;

    [SupportedOSPlatform("linux")]
    private static GatedGameScreenCapture CreateGatedWaylandPortalCapture(
        Func<CancellationToken, Task<bool>>? confirmWaylandScreenShare,
        Action<string>? log,
        string capturePurpose,
        WaylandCaptureFeatures feature
    ) =>
        new GatedGameScreenCapture(
            () => new WaylandPortalGameScreenCapture(confirmWaylandScreenShare, log, capturePurpose),
            log,
            capturePurpose,
            feature
        );
}

internal static class WaylandCaptureSourceSelection
{
    public const string RestoreTokenFileName = "wayland-screen-capture.token";
    public const string ReselectionRequestFileName = "wayland-screen-capture.reselect";

    public static event Action? ReselectionRequested;

    private static int manualSelectionCount;

    public static bool IsManualSelectionInProgress => Volatile.Read(ref manualSelectionCount) > 0;

    /// <summary>Marks a manual source selection so feature captures pause until the returned lease ends.</summary>
    public static IDisposable BeginManualSelection()
    {
        Interlocked.Increment(ref manualSelectionCount);
        return new ManualSelectionLease();
    }

    public static string GetRestoreTokenPath(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(Path.GetFullPath(dataDirectory), RestoreTokenFileName);
    }

    public static string GetReselectionRequestPath(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        return Path.Combine(Path.GetFullPath(dataDirectory), ReselectionRequestFileName);
    }

    /// <summary>Reads the saved portal source token without consuming it.</summary>
    public static string? ReadRestoreToken(string dataDirectory)
    {
        string path = GetRestoreTokenPath(dataDirectory);
        if (!File.Exists(path))
        {
            return null;
        }

        string token = File.ReadAllText(path).Trim();
        return string.IsNullOrWhiteSpace(token) ? null : token;
    }

    /// <summary>Atomically replaces or removes the saved portal source token.</summary>
    public static void StoreRestoreToken(string dataDirectory, string? token)
    {
        string path = GetRestoreTokenPath(dataDirectory);
        if (string.IsNullOrWhiteSpace(token))
        {
            File.Delete(path);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, token);
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(temporaryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    /// <summary>Clears the prior source selection and asks active captures to close.</summary>
    public static void RequestReselection(string dataDirectory)
    {
        string restoreTokenPath = GetRestoreTokenPath(dataDirectory);
        string requestPath = GetReselectionRequestPath(dataDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(requestPath)!);
        if (File.Exists(restoreTokenPath))
        {
            File.Delete(restoreTokenPath);
        }

        File.WriteAllText(requestPath, string.Empty);
        ReselectionRequested?.Invoke();
    }

    public static bool ConsumeReselectionRequest(string dataDirectory)
    {
        string requestPath = GetReselectionRequestPath(dataDirectory);
        if (!File.Exists(requestPath))
        {
            return false;
        }

        File.Delete(requestPath);
        return true;
    }

    private sealed class ManualSelectionLease : IDisposable
    {
        private int disposed;

        /// <summary>Releases this manual-selection lease exactly once.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                Interlocked.Decrement(ref manualSelectionCount);
            }
        }
    }
}

public sealed class UnavailableGameScreenCapture : IGameScreenCapture
{
    public UnavailableGameScreenCapture(string reason)
    {
        UnavailableReason = string.IsNullOrWhiteSpace(reason) ? "Screen capture is unavailable." : reason;
    }

    public bool IsAvailable => false;

    public string UnavailableReason { get; }

    public CapturedPixelBuffer Capture(PixelRect bounds)
    {
        throw new NotSupportedException(UnavailableReason);
    }

    public void Dispose() { }
}

internal sealed class GatedGameScreenCapture : IGameScreenCapture
{
    private readonly object gate = new();
    private readonly Func<IGameScreenCapture> captureFactory;
    private readonly Action<string>? log;
    private readonly string capturePurpose;
    private readonly WaylandCaptureFeatures feature;
    private IGameScreenCapture? inner;
    private IGameScreenCapture? pendingCleanup;
    private bool cleanupInProgress;
    private bool disposed;

    /// <summary>Creates a capture wrapper that follows feature settings and source changes.</summary>
    public GatedGameScreenCapture(
        Func<IGameScreenCapture> captureFactory,
        Action<string>? log = null,
        string capturePurpose = "game-screen detection",
        WaylandCaptureFeatures feature = WaylandCaptureFeatures.None
    )
    {
        this.captureFactory = captureFactory ?? throw new ArgumentNullException(nameof(captureFactory));
        ArgumentException.ThrowIfNullOrWhiteSpace(capturePurpose);
        this.log = log;
        this.capturePurpose = capturePurpose;
        this.feature = feature;
        GameScreenCapture.WaylandPortalEnabledChanged += OnWaylandPortalEnabledChanged;
        GameScreenCapture.WaylandPortalFeaturesChanged += OnWaylandPortalFeaturesChanged;
        WaylandCaptureSourceSelection.ReselectionRequested += OnReselectionRequested;
    }

    /// <summary>Reads capability without starting a session or waiting for previous-session cleanup.</summary>
    public bool IsAvailable =>
        IsAllowed && !Volatile.Read(ref disposed) && Volatile.Read(ref inner)?.IsAvailable != false;

    /// <summary>Describes capability without retrying portal cleanup on the UI thread.</summary>
    public string? UnavailableReason =>
        IsAllowed ? GetLifecycleUnavailableReason() ?? Volatile.Read(ref inner)?.UnavailableReason : GetBlockedReason();

    /// <summary>Reports lifecycle state while leaving potentially blocking cleanup to capture callers.</summary>
    private string? GetLifecycleUnavailableReason()
    {
        lock (gate)
        {
            if (disposed)
            {
                return "The Wayland screen capture session is closed.";
            }

            return pendingCleanup is null ? null : "The previous Wayland capture session is still closing.";
        }
    }

    public CapturedPixelBuffer Capture(PixelRect bounds) => GetOrCreateEnabledCapture().Capture(bounds);

    public CapturedPixelBuffer Capture(PixelRect bounds, PixelRect sourceBounds) =>
        GetOrCreateEnabledCapture().Capture(bounds, sourceBounds);

    /// <summary>Unsubscribes settings events and releases the active or pending capture.</summary>
    public void Dispose()
    {
        GameScreenCapture.WaylandPortalEnabledChanged -= OnWaylandPortalEnabledChanged;
        GameScreenCapture.WaylandPortalFeaturesChanged -= OnWaylandPortalFeaturesChanged;
        WaylandCaptureSourceSelection.ReselectionRequested -= OnReselectionRequested;
        lock (gate)
        {
            if (disposed && inner is null && pendingCleanup is null)
            {
                return;
            }

            disposed = true;
            if (inner is not null)
            {
                pendingCleanup = inner;
                inner = null;
            }
        }

        ReleasePendingCapture();
    }

    /// <summary>Retries pending cleanup before returning or creating an enabled capture.</summary>
    private IGameScreenCapture GetOrCreateEnabledCapture()
    {
        try
        {
            ReleasePendingCapture();
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException("The previous Wayland capture session could not be closed.", exception);
        }

        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            EnsureEnabled();
            if (pendingCleanup is not null)
            {
                throw new InvalidOperationException("The previous Wayland capture session is still closing.");
            }

            return inner ??= captureFactory();
        }
    }

    private bool IsAllowed =>
        !WaylandCaptureSourceSelection.IsManualSelectionInProgress && GameScreenCapture.IsWaylandPortalAllowed(feature);

    /// <summary>Explains why the current feature cannot capture a Wayland frame.</summary>
    private string GetBlockedReason() =>
        WaylandCaptureSourceSelection.IsManualSelectionInProgress
            ? "Wayland capture source selection is in progress."
            : GameScreenCapture.GetWaylandPortalDisabledReason(feature, capturePurpose);

    /// <summary>Rejects capture requests while the feature or manual picker blocks them.</summary>
    private void EnsureEnabled()
    {
        if (!IsAllowed)
        {
            throw new NotSupportedException(GetBlockedReason());
        }
    }

    private void OnWaylandPortalEnabledChanged(bool isEnabled)
    {
        if (isEnabled && IsAllowed)
        {
            return;
        }

        CloseActiveCapture();
    }

    private void OnWaylandPortalFeaturesChanged()
    {
        if (IsAllowed)
        {
            return;
        }

        CloseActiveCapture();
    }

    /// <summary>Closes the current capture when the user requests another portal source.</summary>
    private void OnReselectionRequested() => CloseActiveCapture("the source was changed in Settings");

    /// <summary>Closes an active capture while retaining ownership if cleanup fails.</summary>
    private void CloseActiveCapture(string reason = "capture was disabled in Settings")
    {
        lock (gate)
        {
            if (inner is not null)
            {
                pendingCleanup = inner;
                inner = null;
            }

            if (pendingCleanup is null)
            {
                return;
            }
        }

        try
        {
            if (ReleasePendingCapture(waitForCleanup: false))
            {
                log?.Invoke($"Wayland capture ({capturePurpose}): closed because {reason}.");
            }
        }
        catch (Exception exception)
        {
            log?.Invoke(
                $"Wayland capture ({capturePurpose}): failed to close after {reason}. "
                    + CaptureFailureDiagnostics.Describe(exception)
            );
        }
    }

    /// <summary>Closes pending capture resources without holding the wrapper lock while disposal runs.</summary>
    private bool ReleasePendingCapture(bool waitForCleanup = true)
    {
        IGameScreenCapture? capture;
        lock (gate)
        {
            while (cleanupInProgress)
            {
                if (!waitForCleanup)
                {
                    return false;
                }

                Monitor.Wait(gate);
            }

            capture = pendingCleanup;
            if (capture is null)
            {
                return true;
            }

            cleanupInProgress = true;
        }

        try
        {
            capture.Dispose();
            lock (gate)
            {
                if (ReferenceEquals(pendingCleanup, capture))
                {
                    pendingCleanup = null;
                }
            }

            return true;
        }
        finally
        {
            lock (gate)
            {
                cleanupInProgress = false;
                Monitor.PulseAll(gate);
            }
        }
    }
}

internal sealed class FallbackGameScreenCapture : IGameScreenCapture
{
    private readonly Lock gate = new();
    private readonly Action<string>? log;
    private readonly string capturePurpose;
    private readonly Func<bool>? allowWaylandPortal;
    private readonly Func<string>? waylandPortalUnavailableReason;
    private IGameScreenCapture? primary;
    private IGameScreenCapture? fallback;

    public FallbackGameScreenCapture(
        IGameScreenCapture primary,
        IGameScreenCapture fallback,
        Action<string>? log = null,
        string capturePurpose = "game-screen detection",
        Func<bool>? allowWaylandPortal = null,
        Func<string>? waylandPortalUnavailableReason = null
    )
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(fallback);
        ArgumentException.ThrowIfNullOrWhiteSpace(capturePurpose);
        this.primary = primary;
        this.fallback = fallback;
        this.log = log;
        this.capturePurpose = capturePurpose;
        this.allowWaylandPortal = allowWaylandPortal;
        this.waylandPortalUnavailableReason = waylandPortalUnavailableReason;
    }

    /// <summary>Reads capability without waiting for a capture that may need UI approval.</summary>
    public bool IsAvailable =>
        Volatile.Read(ref primary)?.IsAvailable == true
        || (PortalIsAllowed && Volatile.Read(ref fallback)?.IsAvailable == true);

    /// <summary>Reads capability details without taking the pending frame's lock.</summary>
    public string? UnavailableReason
    {
        get
        {
            IGameScreenCapture? currentPrimary = Volatile.Read(ref primary);
            if (currentPrimary?.IsAvailable == true)
            {
                return currentPrimary.UnavailableReason;
            }

            return PortalIsAllowed
                ? Volatile.Read(ref fallback)?.UnavailableReason ?? currentPrimary?.UnavailableReason
                : GetWaylandPortalUnavailableReason();
        }
    }

    private bool PortalIsAllowed => allowWaylandPortal is null || allowWaylandPortal();

    public CapturedPixelBuffer Capture(PixelRect bounds) => CaptureCore(capture => capture.Capture(bounds));

    public CapturedPixelBuffer Capture(PixelRect bounds, PixelRect sourceBounds) =>
        CaptureCore(capture => capture.Capture(bounds, sourceBounds));

    public void Dispose()
    {
        lock (gate)
        {
            primary?.Dispose();
            fallback?.Dispose();
            primary = null;
            fallback = null;
        }
    }

    private CapturedPixelBuffer CaptureCore(Func<IGameScreenCapture, CapturedPixelBuffer> captureFrame)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(primary is null && fallback is null, this);
            if (primary is not null && primary.IsAvailable)
            {
                try
                {
                    return captureFrame(primary);
                }
                catch (Exception exception) when (GameScreenCapture.IsRecoverableFailure(exception))
                {
                    if (allowWaylandPortal is not null && !allowWaylandPortal())
                    {
                        log?.Invoke(
                            $"Screen capture ({capturePurpose}): X11 capture failed; Wayland portal is disabled in Settings. "
                                + CaptureFailureDiagnostics.Describe(exception)
                        );
                        throw;
                    }

                    log?.Invoke(
                        $"Screen capture ({capturePurpose}): X11 capture failed; switching to the Wayland portal. "
                            + CaptureFailureDiagnostics.Describe(exception)
                    );
                    primary.Dispose();
                    primary = null;
                }
            }

            if (allowWaylandPortal is not null && !allowWaylandPortal())
            {
                throw new NotSupportedException(GetWaylandPortalUnavailableReason());
            }

            return captureFrame(fallback ?? throw new ObjectDisposedException(nameof(FallbackGameScreenCapture)));
        }
    }

    private string GetWaylandPortalUnavailableReason() =>
        waylandPortalUnavailableReason?.Invoke() ?? GameScreenCapture.WaylandPortalDisabledReason;
}

internal sealed class BackoffGameScreenCapture : IGameScreenCapture
{
    private static readonly TimeSpan MaximumBackoff = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FailureReportInterval = TimeSpan.FromMinutes(5);

    private readonly Lock gate = new();
    private readonly TimeProvider timeProvider;
    private readonly Action<string>? log;
    private readonly string capturePurpose;
    private IGameScreenCapture? inner;
    private DateTimeOffset retryAfter;
    private DateTimeOffset lastFailureReportAt;
    private Exception? lastFailure;
    private string? lastFailureSignature;
    private int consecutiveFailures;
    private int suppressedFailureReports;

    public BackoffGameScreenCapture(
        IGameScreenCapture inner,
        TimeProvider? timeProvider = null,
        Action<string>? log = null,
        string capturePurpose = "game-screen detection"
    )
    {
        this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
        this.timeProvider = timeProvider ?? TimeProvider.System;
        ArgumentException.ThrowIfNullOrWhiteSpace(capturePurpose);
        this.log = log;
        this.capturePurpose = capturePurpose;
    }

    /// <summary>Reads capability without waiting for a capture that may need UI approval.</summary>
    public bool IsAvailable => Volatile.Read(ref inner)?.IsAvailable == true;

    /// <summary>Reads capability details without taking the pending frame's lock.</summary>
    public string? UnavailableReason => Volatile.Read(ref inner)?.UnavailableReason;

    public CapturedPixelBuffer Capture(PixelRect bounds) => CaptureCore(capture => capture.Capture(bounds));

    public CapturedPixelBuffer Capture(PixelRect bounds, PixelRect sourceBounds) =>
        CaptureCore(capture => capture.Capture(bounds, sourceBounds));

    public void Dispose()
    {
        lock (gate)
        {
            inner?.Dispose();
            inner = null;
        }
    }

    private CapturedPixelBuffer CaptureCore(Func<IGameScreenCapture, CapturedPixelBuffer> captureFrame)
    {
        lock (gate)
        {
            IGameScreenCapture capture = inner ?? throw new ObjectDisposedException(nameof(BackoffGameScreenCapture));
            DateTimeOffset now = timeProvider.GetUtcNow();
            if (now < retryAfter)
            {
                throw new ScreenCaptureBackoffException(retryAfter - now, lastFailure);
            }

            try
            {
                CapturedPixelBuffer result = captureFrame(capture);
                if (consecutiveFailures > 0)
                {
                    log?.Invoke(
                        $"Screen capture ({capturePurpose}): recovered after {consecutiveFailures:N0} failed "
                            + $"attempts and {suppressedFailureReports:N0} suppressed repeat reports."
                    );
                }

                consecutiveFailures = 0;
                retryAfter = default;
                lastFailure = null;
                lastFailureSignature = null;
                lastFailureReportAt = default;
                suppressedFailureReports = 0;
                return result;
            }
            catch (Exception exception) when (GameScreenCapture.IsRecoverableFailure(exception))
            {
                consecutiveFailures++;
                retryAfter = now + GetBackoff(consecutiveFailures);
                lastFailure = exception;
                ReportFailure(exception, now);
                throw;
            }
        }
    }

    private static TimeSpan GetBackoff(int consecutiveFailures)
    {
        int exponent = Math.Min(Math.Max(consecutiveFailures - 1, 0), 5);
        return TimeSpan.FromSeconds(Math.Min(1 << exponent, MaximumBackoff.TotalSeconds));
    }

    private void ReportFailure(Exception exception, DateTimeOffset now)
    {
        string signature = CaptureFailureDiagnostics.Describe(exception);
        bool shouldReport =
            !string.Equals(signature, lastFailureSignature, StringComparison.Ordinal)
            || lastFailureReportAt == default
            || now - lastFailureReportAt >= FailureReportInterval;
        if (!shouldReport)
        {
            suppressedFailureReports++;
            return;
        }

        string repeatSummary =
            suppressedFailureReports > 0
                ? $" {suppressedFailureReports:N0} matching failure reports were suppressed."
                : string.Empty;
        log?.Invoke(
            $"Screen capture ({capturePurpose}) failed: {signature} Next retry in "
                + $"{Math.Max((retryAfter - now).TotalSeconds, 0):0.0} seconds.{repeatSummary}"
        );
        lastFailureSignature = signature;
        lastFailureReportAt = now;
        suppressedFailureReports = 0;
    }
}

internal sealed class ScreenCaptureBackoffException(TimeSpan remaining, Exception? lastFailure = null)
    : InvalidOperationException(
        lastFailure is null
            ? $"Screen capture will retry in {Math.Max(remaining.TotalSeconds, 0):0.0} seconds."
            : $"Screen capture failed: {lastFailure.Message} Retrying in "
                + $"{Math.Max(remaining.TotalSeconds, 0):0.0} seconds.",
        lastFailure
    );

internal static class CaptureFailureDiagnostics
{
    public static string Describe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var parts = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            parts.Add(current.GetType().Name + ": " + current.Message);
        }

        string chain = string.Join(" <- ", parts);
        string? site = TryDescribeThrowSite(exception);
        return site is null ? chain : chain + " at " + site;
    }

    internal static string? TryDescribeThrowSite(Exception exception)
    {
        Exception root = exception;
        while (root.InnerException is not null)
        {
            root = root.InnerException;
        }

        foreach (StackFrame frame in new StackTrace(root, fNeedFileInfo: true).GetFrames() ?? [])
        {
            if (frame.GetMethod() is not { } method || method.DeclaringType is not { } declaringType)
            {
                continue;
            }

            string typeName = declaringType.FullName ?? declaringType.Name;
            if (
                !typeName.StartsWith("SrvSurvey", StringComparison.Ordinal)
                && !typeName.StartsWith("PipeWire", StringComparison.Ordinal)
            )
            {
                continue;
            }

            string site = declaringType.Name + "." + method.Name;
            int line = frame.GetFileLineNumber();
            return line > 0 ? site + ":" + line.ToString(System.Globalization.CultureInfo.InvariantCulture) : site;
        }

        return null;
    }
}

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsGameScreenCapture : IGameScreenCapture
{
    private const int MaximumCaptureBytes = 256 * 1024 * 1024;
    private const uint SrcCopy = 0x00CC0020;
    private const uint CaptureBlt = 0x40000000;

    public bool IsAvailable => true;

    public string? UnavailableReason => null;

    public CapturedPixelBuffer Capture(PixelRect bounds)
    {
        int byteCount = ValidateBounds(bounds);
        nint screenDc = GetDC(nint.Zero);
        if (screenDc == nint.Zero)
        {
            throw CreateWin32Exception("Could not open the desktop surface.");
        }

        nint memoryDc = nint.Zero;
        nint bitmap = nint.Zero;
        nint previousBitmap = nint.Zero;
        try
        {
            memoryDc = CreateCompatibleDC(screenDc);
            if (memoryDc == nint.Zero)
            {
                throw CreateWin32Exception("Could not create an FSS capture surface.");
            }

            var bitmapInfo = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = bounds.Width,
                    Height = -bounds.Height,
                    Planes = 1,
                    BitCount = 32,
                },
            };
            bitmap = CreateDIBSection(
                screenDc,
                ref bitmapInfo,
                usage: 0,
                out nint pixels,
                section: nint.Zero,
                offset: 0
            );
            if (bitmap == nint.Zero || pixels == nint.Zero)
            {
                throw CreateWin32Exception("Could not allocate the FSS capture buffer.");
            }

            previousBitmap = SelectObject(memoryDc, bitmap);
            if (previousBitmap == nint.Zero || previousBitmap == new nint(-1))
            {
                throw CreateWin32Exception("Could not select the FSS capture buffer.");
            }

            if (
                !BitBlt(memoryDc, 0, 0, bounds.Width, bounds.Height, screenDc, bounds.X, bounds.Y, SrcCopy | CaptureBlt)
            )
            {
                throw CreateWin32Exception("Could not copy the Elite Dangerous window.");
            }

            byte[] managedPixels = new byte[byteCount];
            Marshal.Copy(pixels, managedPixels, 0, managedPixels.Length);
            return new CapturedPixelBuffer(bounds.Width, bounds.Height, managedPixels);
        }
        finally
        {
            if (previousBitmap != nint.Zero && previousBitmap != new nint(-1) && memoryDc != nint.Zero)
            {
                _ = SelectObject(memoryDc, previousBitmap);
            }

            if (bitmap != nint.Zero)
            {
                _ = DeleteObject(bitmap);
            }

            if (memoryDc != nint.Zero)
            {
                _ = DeleteDC(memoryDc);
            }

            _ = ReleaseDC(nint.Zero, screenDc);
        }
    }

    public void Dispose() { }

    private static int ValidateBounds(PixelRect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds), "The capture bounds must have a positive size.");
        }

        long byteCount = checked((long)bounds.Width * bounds.Height * 4);
        if (byteCount > MaximumCaptureBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(bounds),
                "The capture bounds exceed the 256 MiB safety limit."
            );
        }

        return (int)byteCount;
    }

    private static Win32Exception CreateWin32Exception(string context)
    {
        int error = Marshal.GetLastPInvokeError();
        return new Win32Exception(error, context + $" Win32 error {error}.");
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint GetDC(nint window);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int ReleaseDC(nint window, nint deviceContext);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial nint CreateCompatibleDC(nint deviceContext);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial nint CreateDIBSection(
        nint deviceContext,
        ref BitmapInfo bitmapInfo,
        uint usage,
        out nint pixels,
        nint section,
        uint offset
    );

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial nint SelectObject(nint deviceContext, nint graphicsObject);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(
        nint destination,
        int destinationX,
        int destinationY,
        int width,
        int height,
        nint source,
        int sourceX,
        int sourceY,
        uint rasterOperation
    );

    [LibraryImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint graphicsObject);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint deviceContext);

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPixelsPerMeter;
        public int YPixelsPerMeter;
        public uint ColorsUsed;
        public uint ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Color;
    }
}

internal sealed class X11GameScreenCapture : IGameScreenCapture
{
    private const int MaximumCaptureBytes = 256 * 1024 * 1024;
    private const int LsbFirst = 0;
    private const string ConnectionUnavailableReason = "X11 screen capture could not connect to the display.";
    private readonly Lock gate = new();
    private nint display;
    private nuint rootWindow;
    private bool disposed;
    private string? unavailableReason;

    private X11GameScreenCapture() { }

    public bool IsAvailable => !Volatile.Read(ref disposed) && Volatile.Read(ref unavailableReason) is null;

    public string? UnavailableReason =>
        Volatile.Read(ref disposed) ? "The X11 display connection is closed." : Volatile.Read(ref unavailableReason);

    public static IGameScreenCapture? TryCreate()
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            return null;
        }

        return new X11GameScreenCapture();
    }

    public CapturedPixelBuffer Capture(PixelRect bounds)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            EnsureDisplayOpenLocked();

            ValidateBounds(bounds);
            PixelRect captureBounds = ClipToRootWindow(bounds);
            nint image = X11Native.XGetImage(
                display,
                rootWindow,
                captureBounds.X,
                captureBounds.Y,
                (uint)captureBounds.Width,
                (uint)captureBounds.Height,
                nuint.MaxValue,
                X11Native.ZPixmap
            );
            if (image == nint.Zero)
            {
                throw new InvalidOperationException("X11 could not capture the Elite Dangerous window.");
            }

            try
            {
                X11ImageMetadata metadata = Marshal.PtrToStructure<X11ImageMetadata>(image);
                return Decode(metadata);
            }
            finally
            {
                _ = X11Native.XDestroyImage(image);
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            nint currentDisplay = display;
            display = nint.Zero;
            rootWindow = 0;
            X11WindowQuery.CloseDisplay(currentDisplay, recoverTransientDisplay: false);
        }
    }

    private void EnsureDisplayOpenLocked()
    {
        if (display != nint.Zero)
        {
            return;
        }

        if (unavailableReason is not null)
        {
            throw new InvalidOperationException(unavailableReason);
        }

        nint opened = X11WindowQuery.TryOpenDisplay(displayName: null, out _);
        if (opened == nint.Zero)
        {
            unavailableReason = ConnectionUnavailableReason;
            throw new InvalidOperationException(ConnectionUnavailableReason);
        }

        display = opened;
        rootWindow = X11Native.XDefaultRootWindow(opened);
    }

    internal static CapturedPixelBuffer Decode(X11ImageMetadata image)
    {
        if (
            image.Width <= 0
            || image.Height <= 0
            || image.Data == nint.Zero
            || image.BytesPerLine <= 0
            || image.BitsPerPixel is not (16 or 24 or 32)
            || image.RedMask == 0
            || image.GreenMask == 0
            || image.BlueMask == 0
        )
        {
            throw new InvalidDataException("The X11 capture returned an unsupported image layout.");
        }

        int bytesPerPixel = image.BitsPerPixel / 8;
        if (image.BytesPerLine < checked(image.Width * bytesPerPixel))
        {
            throw new InvalidDataException("The X11 capture stride is shorter than a pixel row.");
        }

        long sourceLength = checked((long)image.BytesPerLine * image.Height);
        long targetLength = checked((long)image.Width * image.Height * 4);
        if (sourceLength > MaximumCaptureBytes || targetLength > MaximumCaptureBytes)
        {
            throw new InvalidDataException("The X11 capture exceeds the 256 MiB safety limit.");
        }

        byte[] source = new byte[(int)sourceLength];
        Marshal.Copy(image.Data, source, 0, source.Length);
        byte[] target = new byte[(int)targetLength];
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                int sourceOffset = (y * image.BytesPerLine) + (x * bytesPerPixel);
                ulong pixel = ReadPixel(source.AsSpan(sourceOffset, bytesPerPixel), image.ByteOrder == LsbFirst);
                int targetOffset = ((y * image.Width) + x) * 4;
                target[targetOffset] = ExtractChannel(pixel, image.BlueMask);
                target[targetOffset + 1] = ExtractChannel(pixel, image.GreenMask);
                target[targetOffset + 2] = ExtractChannel(pixel, image.RedMask);
                target[targetOffset + 3] = 255;
            }
        }

        return new CapturedPixelBuffer(image.Width, image.Height, target);
    }

    private static ulong ReadPixel(ReadOnlySpan<byte> bytes, bool littleEndian)
    {
        ulong value = 0;
        if (littleEndian)
        {
            for (int index = bytes.Length - 1; index >= 0; index--)
            {
                value = (value << 8) | bytes[index];
            }
        }
        else
        {
            foreach (byte current in bytes)
            {
                value = (value << 8) | current;
            }
        }

        return value;
    }

    private static byte ExtractChannel(ulong pixel, nuint nativeMask)
    {
        ulong mask = unchecked((ulong)nativeMask);
        int shift = BitOperations.TrailingZeroCount(mask);
        ulong maximum = mask >> shift;
        ulong value = (pixel & mask) >> shift;
        return checked((byte)((value * 255 + (maximum / 2)) / maximum));
    }

    private static void ValidateBounds(PixelRect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds), "The capture bounds must have a positive size.");
        }

        long byteCount = checked((long)bounds.Width * bounds.Height * 4);
        if (byteCount > MaximumCaptureBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(bounds),
                "The capture bounds exceed the 256 MiB safety limit."
            );
        }
    }

    private PixelRect ClipToRootWindow(PixelRect bounds)
    {
        if (
            X11Native.XGetWindowAttributes(display, rootWindow, out X11Native.XWindowAttributes rootAttributes) == 0
            || rootAttributes.Width <= 0
            || rootAttributes.Height <= 0
        )
        {
            throw new InvalidOperationException("X11 could not read the desktop capture bounds.");
        }

        return ClipToRootWindow(bounds, rootAttributes.Width, rootAttributes.Height);
    }

    internal static PixelRect ClipToRootWindow(PixelRect bounds, int rootWidth, int rootHeight)
    {
        ValidateBounds(bounds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rootWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rootHeight);

        long left = Math.Max(0L, bounds.X);
        long top = Math.Max(0L, bounds.Y);
        long right = Math.Min(rootWidth, checked((long)bounds.X + bounds.Width));
        long bottom = Math.Min(rootHeight, checked((long)bounds.Y + bounds.Height));
        if (right <= left || bottom <= top)
        {
            throw new InvalidOperationException("The Elite Dangerous capture area is outside the X11 desktop.");
        }

        return new PixelRect(
            checked((int)left),
            checked((int)top),
            checked((int)(right - left)),
            checked((int)(bottom - top))
        );
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct X11ImageMetadata
    {
        public int Width;
        public int Height;
        public int XOffset;
        public int Format;
        public nint Data;
        public int ByteOrder;
        public int BitmapUnit;
        public int BitmapBitOrder;
        public int BitmapPad;
        public int Depth;
        public int BytesPerLine;
        public int BitsPerPixel;
        public nuint RedMask;
        public nuint GreenMask;
        public nuint BlueMask;
    }
}
