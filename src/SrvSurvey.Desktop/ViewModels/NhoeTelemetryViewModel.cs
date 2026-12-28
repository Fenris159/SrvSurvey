using Avalonia.Threading;
using SrvSurvey.Core.Journal;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.Platform.Overlay;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class NhoeTelemetryViewModel : WorkspaceObservable, IDisposable
{
    private readonly NhoeSettingsStore settings;
    private readonly WaylandCaptureSettingsViewModel wayland;
    private readonly SystemSurveyViewModel survey;
    private readonly SurfaceMiningViewModel mining;
    private readonly NhoeEventReader reader = new();
    private DispatcherTimer? timer;
    private WaylandCaptureFeatures features;
    private string? bridgePath;
    private bool busy;
    private bool isPublishing;
    private long? footfall;
    private TaskCompletionSource<long?>? pendingFootfall;
    private string? failure;

    internal NhoeTelemetryViewModel(
        NhoeSettingsStore settings,
        WaylandCaptureSettingsViewModel wayland,
        SystemSurveyViewModel survey,
        SurfaceMiningViewModel mining,
        string? journalDirectory,
        bool replay
    )
    {
        this.settings = settings;
        this.wayland = wayland;
        this.survey = survey;
        this.mining = mining;
        CanChooseFolder = !replay;
        features = settings.Features;
        wayland.BeforeEnable = DisableTelemetry;
        if (!replay)
        {
            SelectFolder(settings.Folder ?? NhoeSettingsStore.FindGame(journalDirectory), false);
        }
    }

    public bool CanChooseFolder { get; }
    public string? GameFolder { get; private set; }
    public bool IsInstalled { get; private set; }
    public bool IsEnabled
    {
        get => isPublishing;
        set
        {
            if (isPublishing == value || !IsInstalled)
            {
                return;
            }
            bool changedIni;
            try
            {
                changedIni = NhoeSettingsStore.Publishing(GameFolder!) != value;
                if (changedIni)
                {
                    NhoeSettingsStore.Publishing(GameFolder!, value);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failure = e.Message;
                Changed(null);
                return;
            }
            if (value && !TryDisableWayland(changedIni))
            {
                return;
            }
            isPublishing = value;
            failure = null;
            Reset();
        }
    }

    public bool IsFssTuningEnabled
    {
        get => features.HasFlag(WaylandCaptureFeatures.FssTuning);
        set => SetFeature(WaylandCaptureFeatures.FssTuning, value);
    }

    public bool IsFirstFootfallEnabled
    {
        get => features.HasFlag(WaylandCaptureFeatures.FirstFootfall);
        set => SetFeature(WaylandCaptureFeatures.FirstFootfall, value);
    }

    public bool IsSurfaceMiningRigEnabled
    {
        get => features.HasFlag(WaylandCaptureFeatures.SurfaceMiningRig);
        set => SetFeature(WaylandCaptureFeatures.SurfaceMiningRig, value);
    }

    internal Task PendingFootfallUpdate { get; set; } = Task.CompletedTask;
    internal bool UseFirstFootfall => reader.Session != 0 && IsFirstFootfallEnabled;
    public string StatusMessage =>
        failure
        ?? (IsInstalled, IsEnabled, reader.Session) switch
        {
            (false, _, _) => "Choose the Elite game folder containing dinput8.dll and nhoe.ini.",
            (_, false, _) => "NHOE telemetry is off.",
            (_, true, 0) => "Waiting for live NHOE telemetry in the active journal folder.",
            _ => "Receiving live NHOE telemetry.",
        };

    internal void SelectFolder(string? folder, bool save = true)
    {
        if (!CanChooseFolder)
        {
            return;
        }
        GameFolder = folder;
        IsInstalled = NhoeSettingsStore.IsInstalled(folder);
        try
        {
            if (save && IsInstalled)
            {
                settings.Save(folder!, features);
            }
            isPublishing = IsInstalled && !wayland.IsEnabled && NhoeSettingsStore.Publishing(folder!);
            failure = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            isPublishing = false;
            failure = e.Message;
        }
        Reset();
    }

    private bool TryDisableWayland(bool rollbackIni)
    {
        if (!wayland.IsEnabled)
        {
            return true;
        }
        wayland.IsEnabled = false;
        if (!wayland.IsEnabled)
        {
            return true;
        }
        failure = wayland.StatusMessage;
        if (rollbackIni)
        {
            try
            {
                NhoeSettingsStore.Publishing(GameFolder!, false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failure = $"{LocalizationCatalog.TranslateLabel(wayland.StatusMessage)} ({e.Message})";
            }
        }
        Changed(null);
        return false;
    }

    private bool DisableTelemetry()
    {
        IsEnabled = false;
        return !IsEnabled;
    }

    private void SetFeature(WaylandCaptureFeatures feature, bool enabled)
    {
        if (!IsEnabled || features.HasFlag(feature) == enabled)
        {
            return;
        }
        WaylandCaptureFeatures next = enabled ? features | feature : features & ~feature;
        settings.Save(GameFolder!, next);
        features = next;
        UpdateSource(feature);
        Changed(null);
    }

    internal void ObserveJournal(JournalMonitorUpdate? update)
    {
        string? folder = update?.ConfiguredJournalDirectory ?? Path.GetDirectoryName(update?.JournalPath);
        string? path =
            update is null
            || folder is null
            || update.IsCompanionDirectorySuperseded
            || update.IsAwaitingCommanderIdentity
                ? null
                : Path.Combine(folder, "edup-nhoe-events.bin");
        if (bridgePath != path || update?.IsBootstrapRead == true)
        {
            bridgePath = path;
            Reset();
        }
    }

    internal void Start()
    {
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += OnTick;
        UpdateTimer();
    }

    private void UpdateTimer()
    {
        timer?.IsEnabled = IsEnabled && bridgePath is not null;
    }

    private async void OnTick(object? sender, EventArgs args) =>
        await PollAsync(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    internal async Task PollAsync(long now)
    {
        if (!IsEnabled || bridgePath is null || busy)
        {
            return;
        }
        Task persistence = Task.CompletedTask;
        busy = true;
        try
        {
            ulong previous = reader.Session;
            IReadOnlyList<NhoeEvent> events = reader.Read(bridgePath, now);
            if (reader.Session != previous)
            {
                UpdateSource();
            }
            foreach (NhoeEvent item in events)
            {
                if (item.EventId == NhoeEvent.FullyTunedReticuleAppear && IsFssTuningEnabled)
                {
                    survey.OnNhoeTuned(item.UnixMs);
                }
                else if (item.EventId == NhoeEvent.FirstFootfallIdent && UseFirstFootfall)
                {
                    footfall = item.UnixMs;
                    if (pendingFootfall?.TrySetResult(footfall) == true)
                    {
                        footfall = null;
                        persistence = PendingFootfallUpdate;
                    }
                }
                else if (mining.UseNhoeRigs && item.SemanticId != 0)
                {
                    await mining.ApplyNhoeRigAsync(item);
                }
            }
        }
        finally
        {
            busy = false;
        }
        await persistence;
    }

    internal async Task<bool> DetectFootfallAsync(long disembarked, CancellationToken cancellationToken)
    {
        pendingFootfall?.TrySetResult(null);
        long? detected = footfall;
        footfall = null;
        if (detected is null || detected < disembarked - 2000)
        {
            var pending = new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);
            pendingFootfall = pending;
            try
            {
                detected = await pending.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            catch (TimeoutException)
            {
                return false;
            }
            finally
            {
                if (pendingFootfall == pending)
                {
                    pendingFootfall = null;
                }
            }
        }
        long? elapsed = detected - disembarked;
        return elapsed is >= -2000 and <= 15000;
    }

    private void Reset()
    {
        reader.Reset();
        UpdateSource();
        UpdateTimer();
        Changed(null);
    }

    private void UpdateSource(WaylandCaptureFeatures? changed = null)
    {
        if (changed is null or WaylandCaptureFeatures.FirstFootfall)
        {
            footfall = null;
            pendingFootfall?.TrySetResult(null);
        }
        if (changed is null or WaylandCaptureFeatures.FssTuning)
        {
            survey.UseNhoeFss = reader.Session != 0 && IsFssTuningEnabled;
        }
        if (changed is null or WaylandCaptureFeatures.SurfaceMiningRig)
        {
            mining.SetNhoeRigSession(IsSurfaceMiningRigEnabled ? reader.Session : 0);
        }
        Changed(nameof(StatusMessage));
    }

    public void Dispose()
    {
        timer?.Stop();
        timer?.Tick -= OnTick;
        pendingFootfall?.TrySetResult(null);
        reader.Dispose();
    }
}
