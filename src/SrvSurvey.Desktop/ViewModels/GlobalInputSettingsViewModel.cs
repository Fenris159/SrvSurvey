using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using SrvSurvey.Desktop.Input;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Platform.Overlay;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class GlobalInputSettingsViewModel : INotifyPropertyChanged
{
    private readonly GlobalInputSettingsStore store;
    private readonly IControllerDeviceProvider controllerDeviceProvider;
    private GlobalInputSettings settings;
    private string persistenceStatus = string.Empty;
    private string runtimeStatus;
    private string controllerRuntimeStatus;
    private string controllerDiscoveryStatus = string.Empty;
    private string lastActionStatus = string.Empty;
    private IReadOnlyList<ControllerDeviceInfo> discoveredDevices = [];
    private IReadOnlyList<ControllerDeviceOptionViewModel> controllerDevices = [];
    private ControllerDeviceOptionViewModel? selectedController;
    private KeyboardInputDiagnostics keyboardDiagnostics;
    private IReadOnlyList<KeyboardInputSourceOption> keyboardSourceOptions = [];
    private readonly WorkspaceCommand desktopShortcutSettingsCommand;
    private Func<Task>? openDesktopShortcutSettings;
    private bool openingDesktopShortcutSettings;
    private string? desktopShortcutSettingsError;
    private bool controllerDevicesDiscovered;

    /// <summary>Loads profile-scoped bindings and source preferences and prepares keyboard recovery controls.</summary>
    public GlobalInputSettingsViewModel(
        GlobalInputSettingsStore store,
        OverlayPlatformCapabilities capabilities,
        IControllerDeviceProvider? controllerDeviceProvider = null,
        bool deferControllerDiscovery = false
    )
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.controllerDeviceProvider = controllerDeviceProvider ?? new SdlControllerDeviceProvider();
        Capabilities = capabilities ?? throw new ArgumentNullException(nameof(capabilities));
        keyboardDiagnostics = KeyboardInputHost.InitialDiagnostics(capabilities.Host);
        settings = store.Load();
        Bindings = GlobalInputActionCatalog
            .All.Select(definition => new InputBindingViewModel(
                definition,
                settings.Bindings.GetValueOrDefault(definition.Action) ?? definition.DefaultChord,
                settings.BindingDevices.GetValueOrDefault(definition.Action),
                SaveBinding,
                ResolveBindingDeviceName
            ))
            .ToArray();
        ResetBindingsCommand = new WorkspaceCommand(ResetBindings);
        ResetKeyboardDetectionCommand = new WorkspaceCommand(ResetKeyboardDetection);
        desktopShortcutSettingsCommand = new WorkspaceCommand(
            () => _ = OpenDesktopShortcutSettingsAsync(),
            () => CanOpenDesktopShortcutSettings
        );
        UpdateKeyboardDiagnostics(keyboardDiagnostics);
        MiningBindings = Bindings
            .Where(binding => binding.Definition.Action is >= GlobalInputAction.Track1 and <= GlobalInputAction.Track6)
            .ToArray();
        RefreshControllersCommand = new WorkspaceCommand(RefreshControllerDevices);
        runtimeStatus = IsKeyboardAvailable ? "Global keyboard input is ready to start." : Capabilities.StatusText;
        controllerRuntimeStatus = IsControllerAvailable
            ? "Controller input is ready to start."
            : "Controller input is unavailable on this platform.";
        if (!deferControllerDiscovery)
        {
            RefreshControllerDevices();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler<GlobalInputSettingsChangedEventArgs>? SettingsChanged;
    public event EventHandler? KeyboardDetectionResetRequested;

    public OverlayPlatformCapabilities Capabilities { get; }

    public IReadOnlyList<InputBindingViewModel> Bindings { get; }

    public IReadOnlyList<InputBindingViewModel> MiningBindings { get; }

    public ICommand DesktopShortcutSettingsCommand => desktopShortcutSettingsCommand;
    public bool IsDesktopShortcutSettingsVisible => keyboardDiagnostics.DesktopShortcutSettings is not null;
    public bool CanOpenDesktopShortcutSettings =>
        KeyboardEnabled
        && openDesktopShortcutSettings is not null
        && keyboardDiagnostics.DesktopShortcutSettings?.CanOpen == true
        && !openingDesktopShortcutSettings;
    public string DesktopShortcutSettingsStatus =>
        desktopShortcutSettingsError ?? keyboardDiagnostics.DesktopShortcutSettings?.Status ?? string.Empty;

    /// <summary>Displays readable desktop grants separately from the compact desktop shortcut status.</summary>
    public string ApprovedDesktopShortcuts =>
        string.Join('\n', keyboardDiagnostics.DesktopShortcutSettings?.ApprovedShortcuts ?? []);
    public bool HasApprovedDesktopShortcuts => keyboardDiagnostics.DesktopShortcutSettings?.ApprovedShortcuts.Count > 0;

    /// <summary>Connects the explicit desktop settings button without invoking registration or opening a dialog.</summary>
    public void SetDesktopShortcutSettingsHandler(Func<Task>? handler)
    {
        openDesktopShortcutSettings = handler;
        desktopShortcutSettingsCommand.Refresh();
    }

    /// <summary>Serializes button requests and reports failures without an unobserved UI task exception.</summary>
    internal async Task OpenDesktopShortcutSettingsAsync()
    {
        if (!CanOpenDesktopShortcutSettings)
        {
            return;
        }
        openingDesktopShortcutSettings = true;
        desktopShortcutSettingsError = null;
        desktopShortcutSettingsCommand.Refresh();
        OnPropertyChanged(nameof(DesktopShortcutSettingsStatus));
        try
        {
            await openDesktopShortcutSettings!();
        }
        catch (OperationCanceledException)
        {
            // Disabling keyboard input or closing SrvSurvey cancels the desktop request.
        }
        catch (Exception)
        {
            desktopShortcutSettingsError =
                "Desktop shortcut settings could not open. Try again when the desktop portal is available.";
        }
        finally
        {
            openingDesktopShortcutSettings = false;
            desktopShortcutSettingsCommand.Refresh();
            OnPropertyChanged(nameof(DesktopShortcutSettingsStatus));
        }
    }

    public ICommand ResetBindingsCommand { get; }
    public ICommand ResetKeyboardDetectionCommand { get; }
    public IReadOnlyList<KeyboardInputSourceOption> KeyboardSourceOptions => keyboardSourceOptions;

    /// <summary>Persists one manual input preference for every keyboard shortcut in this profile.</summary>
    public KeyboardInputSourceOption SelectedKeyboardSource
    {
        get => keyboardSourceOptions.First(option => option.Mode == settings.KeyboardSource);
        set
        {
            if (value is null || !value.IsAvailable)
            {
                OnPropertyChanged();
                return;
            }
            if (value.Mode != settings.KeyboardSource)
            {
                Apply(settings with { KeyboardSource = value.Mode });
                OnPropertyChanged();
                OnPropertyChanged(nameof(KeyboardSourceDetails));
                OnPropertyChanged(nameof(KeyboardSourceStatus));
            }
        }
    }

    public string KeyboardSourceDetails => SelectedKeyboardSource.Details;
    public string KeyboardFocusStatus => keyboardDiagnostics.FocusStatus;
    public string LastKeyboardInput => keyboardDiagnostics.LastInput;
    public string KeyboardSourceStatus
    {
        get
        {
            if (settings.KeyboardSource == KeyboardInputMode.Automatic)
            {
                return keyboardDiagnostics.SelectedSource is { } source
                    ? $"Automatic - using {LocalizationCatalog.TranslateLabel(keyboardSourceOptions.First(option => option.Mode == source).Label)}."
                    : "Automatic - waiting for a shortcut with Elite Dangerous focused.";
            }
            string unavailable = SelectedKeyboardSource.IsAvailable ? string.Empty : " (unavailable)";
            return $"Manual - {LocalizationCatalog.TranslateLabel(SelectedKeyboardSource.Label)}{LocalizationCatalog.TranslateLabel(unavailable)}.";
        }
    }

    /// <summary>Updates source choices and diagnostics without changing saved bindings or granting permissions.</summary>
    public void UpdateKeyboardDiagnostics(KeyboardInputDiagnostics diagnostics)
    {
        if (keyboardSourceOptions.Count > 0 && keyboardDiagnostics == diagnostics)
        {
            return;
        }
        keyboardDiagnostics = diagnostics;
        keyboardSourceOptions = diagnostics.SourceOptions;
        OnPropertyChanged(nameof(KeyboardSourceOptions));
        OnPropertyChanged(nameof(SelectedKeyboardSource));
        OnPropertyChanged(nameof(KeyboardSourceDetails));
        OnPropertyChanged(nameof(KeyboardSourceStatus));
        OnPropertyChanged(nameof(KeyboardFocusStatus));
        OnPropertyChanged(nameof(LastKeyboardInput));
        desktopShortcutSettingsError = null;
        OnPropertyChanged(nameof(DesktopShortcutSettingsStatus));
        OnPropertyChanged(nameof(ApprovedDesktopShortcuts));
        OnPropertyChanged(nameof(HasApprovedDesktopShortcuts));
        desktopShortcutSettingsCommand.Refresh();
    }

    /// <summary>Returns to Automatic and requests fresh session detection while preserving bindings and approvals.</summary>
    private void ResetKeyboardDetection()
    {
        if (settings.KeyboardSource != KeyboardInputMode.Automatic)
        {
            Apply(settings with { KeyboardSource = KeyboardInputMode.Automatic });
            OnPropertyChanged(nameof(SelectedKeyboardSource));
            OnPropertyChanged(nameof(KeyboardSourceDetails));
            OnPropertyChanged(nameof(KeyboardSourceStatus));
        }
        KeyboardDetectionResetRequested?.Invoke(this, EventArgs.Empty);
    }

    public ICommand RefreshControllersCommand { get; }

    public bool IsKeyboardAvailable => KeyboardInputHost.CanEnableKeyboard(Capabilities);

    public bool IsControllerAvailable =>
        Capabilities.Host
            is OverlayHostKind.Windows
                or OverlayHostKind.LinuxX11
                or OverlayHostKind.LinuxXWayland
                or OverlayHostKind.LinuxWayland;

    public IReadOnlyList<ControllerDeviceOptionViewModel> ControllerDevices
    {
        get => controllerDevices;
        private set
        {
            if (ReferenceEquals(controllerDevices, value))
            {
                return;
            }

            controllerDevices = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasControllerDevices));
        }
    }

    public bool HasControllerDevices => ControllerDevices.Count > 0;

    public bool CanEnableControllerInput =>
        IsControllerAvailable && (selectedController is not null || !controllerDevicesDiscovered);

    /// <summary>Runs initial SDL controller discovery once when constructor discovery was deferred.</summary>
    public void EnsureControllerDevicesDiscovered()
    {
        if (!controllerDevicesDiscovered)
        {
            RefreshControllerDevices();
        }
    }

    public ControllerDeviceOptionViewModel? SelectedController
    {
        get => selectedController;
        set
        {
            if (
                string.Equals(selectedController?.Id, value?.Id, StringComparison.Ordinal)
                && string.Equals(settings.ControllerDeviceId, value?.Id, StringComparison.Ordinal)
            )
            {
                return;
            }

            selectedController = value;
            Apply(
                settings with
                {
                    ControllerDeviceId = value?.Id,
                    ControllerEnabled = value is not null && settings.ControllerEnabled,
                }
            );
            OnPropertyChanged();
            OnPropertyChanged(nameof(ControllerEnabled));
            OnPropertyChanged(nameof(CanEnableControllerInput));
        }
    }

    /// <summary>Persists keyboard enablement and updates whether desktop configuration can be opened.</summary>
    public bool KeyboardEnabled
    {
        get => settings.KeyboardEnabled;
        set
        {
            if (value == settings.KeyboardEnabled || (value && !IsKeyboardAvailable))
            {
                return;
            }

            Apply(settings with { KeyboardEnabled = value });
            OnPropertyChanged();
            OnPropertyChanged(nameof(AreKeyChordsOff));
            desktopShortcutSettingsCommand.Refresh();
        }
    }

    /// <summary>True while hotkeys do nothing until the player turns key chords on. Never true where that is impossible.</summary>
    public bool AreKeyChordsOff => IsKeyboardAvailable && !KeyboardEnabled;

    public bool ControllerEnabled
    {
        get => settings.ControllerEnabled;
        set
        {
            if (value == settings.ControllerEnabled)
            {
                return;
            }

            if (value)
            {
                EnsureControllerDevicesDiscovered();
            }

            string? effectiveDeviceId = selectedController?.Id ?? settings.ControllerDeviceId;
            if (value && (!IsControllerAvailable || string.IsNullOrWhiteSpace(effectiveDeviceId)))
            {
                return;
            }

            Apply(
                settings with
                {
                    ControllerEnabled = value,
                    ControllerDeviceId = value ? effectiveDeviceId : settings.ControllerDeviceId,
                }
            );
            OnPropertyChanged();
        }
    }

    public string RuntimeStatus
    {
        get => runtimeStatus;
        private set => SetField(ref runtimeStatus, value);
    }

    public string ControllerRuntimeStatus
    {
        get => controllerRuntimeStatus;
        private set => SetField(ref controllerRuntimeStatus, value);
    }

    public string ControllerDiscoveryStatus
    {
        get => controllerDiscoveryStatus;
        private set => SetField(ref controllerDiscoveryStatus, value);
    }

    public string PersistenceStatus
    {
        get => persistenceStatus;
        private set
        {
            if (SetField(ref persistenceStatus, value))
            {
                OnPropertyChanged(nameof(HasPersistenceStatus));
            }
        }
    }

    public bool HasPersistenceStatus => PersistenceStatus.Length > 0;

    public string LastActionStatus
    {
        get => lastActionStatus;
        private set
        {
            if (SetField(ref lastActionStatus, value))
            {
                OnPropertyChanged(nameof(HasLastActionStatus));
            }
        }
    }

    public bool HasLastActionStatus => LastActionStatus.Length > 0;

    public GlobalInputSettings CurrentSettings => settings;

    public void UpdateRuntimeStatus(string status)
    {
        RuntimeStatus = status;
    }

    public void UpdateControllerRuntimeStatus(string status)
    {
        ControllerRuntimeStatus = status;
    }

    public void ReportAction(GlobalInputAction action, bool handled)
    {
        GlobalInputActionDefinition definition = GlobalInputActionCatalog.Get(action);
        LastActionStatus = handled
            ? $"Shortcut received: {LocalizationCatalog.TranslateLabel(definition.DisplayName)}."
            : $"Shortcut received: {LocalizationCatalog.TranslateLabel(definition.DisplayName)}; it is not available in the current game context.";
    }

    private void SaveBinding(InputBindingViewModel binding, string chord, string? deviceId)
    {
        var bindings = settings.Bindings.ToDictionary();
        bindings[binding.Definition.Action] = chord;
        var bindingDevices = settings.BindingDevices.ToDictionary();
        if (InputChord.IsSdlControllerChord(chord) && !string.IsNullOrWhiteSpace(deviceId))
        {
            bindingDevices[binding.Definition.Action] = deviceId.Trim();
        }
        else
        {
            bindingDevices.Remove(binding.Definition.Action);
        }

        Apply(settings with { Bindings = bindings, BindingDevices = bindingDevices });
    }

    private void ResetBindings()
    {
        var bindings = GlobalInputActionCatalog.All.ToDictionary(
            definition => definition.Action,
            definition => definition.DefaultChord
        );
        foreach (InputBindingViewModel binding in Bindings)
        {
            binding.Reset(bindings[binding.Definition.Action]);
        }

        Apply(settings with { Bindings = bindings, BindingDevices = new Dictionary<GlobalInputAction, string>() });
    }

    private void RefreshControllerDevices()
    {
        controllerDevicesDiscovered = true;
        if (!IsControllerAvailable)
        {
            discoveredDevices = [];
            ControllerDevices = [];
            selectedController = null;
            OnPropertyChanged(nameof(SelectedController));
            OnPropertyChanged(nameof(CanEnableControllerInput));
            RefreshBindingDeviceLabels();
            ControllerDiscoveryStatus = "SDL controller discovery is unavailable on this platform.";
            return;
        }

        ControllerDeviceDiscoveryResult result = controllerDeviceProvider.Discover();
        discoveredDevices = result.Devices;
        (List<ControllerDeviceOptionViewModel> devices, ControllerDeviceOptionViewModel? configured, bool migrateId) =
            BuildControllerOptions(result.Devices, settings.ControllerDeviceId);

        ControllerDevices = devices;
        selectedController = configured;
        if (migrateId && configured is not null)
        {
            Apply(settings with { ControllerDeviceId = configured.Id });
        }
        OnPropertyChanged(nameof(SelectedController));
        OnPropertyChanged(nameof(CanEnableControllerInput));
        RefreshBindingDeviceLabels();
        ControllerDiscoveryStatus =
            result.ErrorMessage
            ?? (
                result.Devices.Count switch
                {
                    0 => "No controllers are currently connected.",
                    1 => "Found 1 connected controller.",
                    _ => $"Found {result.Devices.Count} connected controllers.",
                }
            );
    }

    private void RefreshBindingDeviceLabels()
    {
        foreach (InputBindingViewModel binding in Bindings)
        {
            binding.RefreshDeviceLabel();
        }
    }

    private string? ResolveBindingDeviceName(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return null;
        }

        ControllerDeviceInfo? matched = SdlControllerDeviceProvider.MatchDevice(discoveredDevices, deviceId);
        if (matched is not null)
        {
            return matched.Name;
        }

        string? hardwareName = TryExtractUsbDeviceName(deviceId);
        return hardwareName is null ? "Disconnected controller" : $"{hardwareName} (disconnected)";
    }

    private static string? TryExtractUsbDeviceName(string deviceId)
    {
        int suffixStart = deviceId.IndexOf('#', StringComparison.Ordinal);
        string core = suffixStart >= 0 ? deviceId[..suffixStart] : deviceId;
        string[] parts = core.Split(':', 5);
        if (
            parts.Length < 5
            || !string.Equals(parts[0], "usb", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(parts[4])
        )
        {
            return null;
        }

        return parts[4].Trim();
    }

    private static (
        List<ControllerDeviceOptionViewModel> Devices,
        ControllerDeviceOptionViewModel? Configured,
        bool MigrateId
    ) BuildControllerOptions(IReadOnlyList<ControllerDeviceInfo> discovered, string? configuredId)
    {
        var allControllersOption = new ControllerDeviceOptionViewModel(
            SdlControllerDeviceProvider.AllControllersId,
            "All connected controllers",
            "Listen to every connected SDL gamepad, joystick, or HOTAS with per-binding device matching.",
            IsConnected: discovered.Count > 0
        );
        var devices = new List<ControllerDeviceOptionViewModel>(discovered.Count + 2) { allControllersOption };
        if (
            string.IsNullOrWhiteSpace(configuredId)
            || SdlControllerDeviceProvider.IsAllControllersSelection(configuredId)
        )
        {
            devices.AddRange(
                discovered.Select(device => new ControllerDeviceOptionViewModel(
                    device.Id,
                    device.Name,
                    device.Description,
                    IsConnected: true
                ))
            );
            return (devices, allControllersOption, MigrateId: false);
        }

        ControllerDeviceInfo? matched = SdlControllerDeviceProvider.MatchDevice(discovered, configuredId);
        bool matchedFallback = matched is not null && matched.MatchesFallbackId(configuredId);
        string? targetId = matchedFallback ? matched!.FallbackId : matched?.Id;
        devices.AddRange(
            discovered.Select(device =>
            {
                string optionId =
                    matchedFallback && ReferenceEquals(device, matched) && targetId is not null ? targetId : device.Id;
                return new ControllerDeviceOptionViewModel(
                    optionId,
                    device.Name,
                    device.Description,
                    IsConnected: true
                );
            })
        );
        ControllerDeviceOptionViewModel? configured = matched is null
            ? null
            : devices.FirstOrDefault(device => string.Equals(device.Id, targetId, StringComparison.Ordinal));
        if (configured is null)
        {
            configured = new ControllerDeviceOptionViewModel(
                configuredId,
                "Previously selected controller",
                "Not currently connected; input will resume when it returns.",
                IsConnected: false
            );
            devices.Add(configured);
        }

        bool migrateId = matched is not null && !string.Equals(configured.Id, configuredId, StringComparison.Ordinal);
        return (devices, configured, migrateId);
    }

    private void Apply(GlobalInputSettings updatedSettings)
    {
        settings = updatedSettings;
        try
        {
            store.Save(settings);
            PersistenceStatus = string.Empty;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            PersistenceStatus = "Input settings changed for this session but could not be saved: " + exception.Message;
        }

        SettingsChanged?.Invoke(this, new GlobalInputSettingsChangedEventArgs(settings));
    }

    private bool SetField(ref string field, string value, [CallerMemberName] string? propertyName = null)
    {
        if (string.Equals(field, value, StringComparison.Ordinal))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class GlobalInputSettingsChangedEventArgs(GlobalInputSettings settings) : EventArgs
{
    public GlobalInputSettings Settings { get; } = settings;
}

public sealed record ControllerDeviceOptionViewModel(
    string Id,
    string DisplayName,
    string Description,
    bool IsConnected
);
