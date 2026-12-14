using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using SrvSurvey.Core.Journal;
using SrvSurvey.Desktop.Configuration;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class PulseOverlayViewModel : INotifyPropertyChanged
{
    private static readonly TimeSpan PulseDuration = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ScoCooldownDuration = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ScoReadyThreshold = TimeSpan.FromSeconds(9);
    private readonly PulseOverlaySettingsStore settingsStore;
    private readonly TimeProvider timeProvider;
    private PulseOverlayPreferences preferences;
    private DateTimeOffset? pulseExpiresAtUtc;
    private DateTimeOffset? scoStoppedAtUtc;
    private bool supercruiseOverdrive;
    private EliteStatus? status;
    private string? musicTrack;
    private string settingsStatus = string.Empty;
    private bool lastShouldShow;
    private double lastPulseHeight;
    private bool lastIsScoActive;
    private bool lastIsScoCoolingDown;
    private bool lastIsScoReady;
    private double lastScoIndicatorTop;

    public PulseOverlayViewModel(PulseOverlaySettingsStore settingsStore, TimeProvider? timeProvider = null)
    {
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        this.timeProvider = timeProvider ?? TimeProvider.System;
        preferences = settingsStore.Load();
        lastShouldShow = ShouldShow;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool Enabled
    {
        get => preferences.Enabled;
        set
        {
            if (value == preferences.Enabled)
            {
                return;
            }

            preferences = preferences with { Enabled = value };
            SavePreferences();
            lastShouldShow = ShouldShow;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HideJournalWriteTimer));
            OnPropertyChanged(nameof(ShouldShow));
        }
    }

    /// <summary>
    /// Upstream FormSettings polarity for hideJournalWriteTimer: checked hides the entire
    /// PlotPulse overlay (journal pulse and SCO indicator). There is no separate timer-only flag.
    /// </summary>
    public bool HideJournalWriteTimer
    {
        get => !Enabled;
        set => Enabled = !value;
    }

    public bool ShouldShow
    {
        get
        {
            OverlayGameMode mode = OverlayGameModeResolver.Resolve(status, musicTrack: musicTrack);
            return Enabled && mode is not OverlayGameMode.GalaxyMap and not OverlayGameMode.SystemMap;
        }
    }

    public double PulseHeight
    {
        get
        {
            if (pulseExpiresAtUtc is not { } expires)
            {
                return 0;
            }

            double remaining = (expires - timeProvider.GetUtcNow()).TotalSeconds;
            return Math.Clamp(remaining / PulseDuration.TotalSeconds * 20, 0, 20);
        }
    }

    public bool IsScoActive => supercruiseOverdrive;

    public bool IsScoCoolingDown =>
        !supercruiseOverdrive && GetScoElapsed() is { } elapsed && elapsed < ScoReadyThreshold;

    public bool IsScoReady =>
        !supercruiseOverdrive
        && GetScoElapsed() is { } elapsed
        && elapsed >= ScoReadyThreshold
        && elapsed < ScoCooldownDuration;

    public double ScoIndicatorTop
    {
        get
        {
            double elapsed = GetScoElapsed()?.TotalSeconds ?? 0;
            return Math.Clamp(elapsed * 2, 0, 20);
        }
    }

    public string SettingsStatus
    {
        get => settingsStatus;
        private set
        {
            if (settingsStatus == value)
            {
                return;
            }

            settingsStatus = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSettingsStatus));
        }
    }

    public bool HasSettingsStatus => !string.IsNullOrWhiteSpace(SettingsStatus);

    /// <summary>
    /// Installs a representative journal/SCO state for the position editor.
    /// </summary>
    internal void InstallEditorPreview(PulseEditorPreviewState state = PulseEditorPreviewState.ScoCooling)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        pulseExpiresAtUtc = now + TimeSpan.FromSeconds(6);
        (bool isActive, DateTimeOffset? stoppedAtUtc) = state switch
        {
            PulseEditorPreviewState.ScoActive => (true, (DateTimeOffset?)null),
            PulseEditorPreviewState.ScoReady => (false, now - ScoReadyThreshold),
            PulseEditorPreviewState.JournalPulse => (false, (DateTimeOffset?)null),
            _ => (false, now - TimeSpan.FromSeconds(4)),
        };
        supercruiseOverdrive = isActive;
        scoStoppedAtUtc = stoppedAtUtc;
        RaiseRuntimeProperties();
    }

    public void ApplyUpdate(
        IReadOnlyList<JournalEventEnvelope> journalEvents,
        EliteStatus? status,
        bool isBootstrapRead
    )
    {
        ArgumentNullException.ThrowIfNull(journalEvents);
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (!isBootstrapRead && (journalEvents.Count > 0 || status is not null))
        {
            pulseExpiresAtUtc = now + PulseDuration;
        }

        if (status is not null)
        {
            bool nextOverdrive = status.SupercruiseOverdrive;
            if (!isBootstrapRead && supercruiseOverdrive && !nextOverdrive)
            {
                scoStoppedAtUtc = now;
            }
            else if (nextOverdrive)
            {
                scoStoppedAtUtc = null;
            }

            supercruiseOverdrive = nextOverdrive;
            this.status = status;
        }

        foreach (JournalEventEnvelope journalEvent in journalEvents)
        {
            if (journalEvent.EventName is "Fileheader" or "LoadGame")
            {
                musicTrack = null;
            }
            else if (
                journalEvent.EventName == "Music"
                && journalEvent.Payload.TryGetProperty("MusicTrack", out JsonElement track)
            )
            {
                musicTrack = track.GetString();
            }
        }

        RaiseRuntimeProperties();
    }

    public void Refresh()
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (pulseExpiresAtUtc <= now)
        {
            pulseExpiresAtUtc = null;
        }

        if (scoStoppedAtUtc is { } stopped && now - stopped >= ScoCooldownDuration)
        {
            scoStoppedAtUtc = null;
        }

        RaiseRuntimeProperties();
    }

    internal bool HasActiveCountdown => pulseExpiresAtUtc is not null || scoStoppedAtUtc is not null;

    private TimeSpan? GetScoElapsed()
    {
        if (scoStoppedAtUtc is not { } stopped)
        {
            return null;
        }

        return timeProvider.GetUtcNow() - stopped;
    }

    private void SavePreferences()
    {
        try
        {
            settingsStore.Save(preferences);
            SettingsStatus = string.Empty;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SettingsStatus =
                "Pulse overlay preference changed for this session " + "but could not be saved: " + exception.Message;
        }
    }

    private void RaiseRuntimeProperties()
    {
        NotifyIfChanged(ref lastShouldShow, ShouldShow, nameof(ShouldShow));
        NotifyIfChanged(ref lastPulseHeight, PulseHeight, nameof(PulseHeight));
        NotifyIfChanged(ref lastIsScoActive, IsScoActive, nameof(IsScoActive));
        NotifyIfChanged(ref lastIsScoCoolingDown, IsScoCoolingDown, nameof(IsScoCoolingDown));
        NotifyIfChanged(ref lastIsScoReady, IsScoReady, nameof(IsScoReady));
        NotifyIfChanged(ref lastScoIndicatorTop, ScoIndicatorTop, nameof(ScoIndicatorTop));
    }

    private void NotifyIfChanged<T>(ref T lastValue, T currentValue, string propertyName)
        where T : IEquatable<T>
    {
        if (lastValue.Equals(currentValue))
        {
            return;
        }

        lastValue = currentValue;
        OnPropertyChanged(propertyName);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

internal enum PulseEditorPreviewState
{
    ScoCooling,
    ScoActive,
    ScoReady,
    JournalPulse,
}
