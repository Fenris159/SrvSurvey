using System.ComponentModel;
using System.Runtime.CompilerServices;
using SrvSurvey.Desktop.Input;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class InputBindingViewModel : INotifyPropertyChanged
{
    private readonly Action<InputBindingViewModel, string, string?> save;
    private readonly Func<string?, string?>? resolveDeviceName;
    private string chord;
    private string? deviceId;
    private string validationMessage = string.Empty;

    public InputBindingViewModel(
        GlobalInputActionDefinition definition,
        string chord,
        Action<InputBindingViewModel, string> save
    )
        : this(definition, chord, deviceId: null, WrapSave(save), resolveDeviceName: null) { }

    public InputBindingViewModel(
        GlobalInputActionDefinition definition,
        string chord,
        string? deviceId,
        Action<InputBindingViewModel, string, string?> save,
        Func<string?, string?>? resolveDeviceName = null
    )
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        this.save = save ?? throw new ArgumentNullException(nameof(save));
        this.resolveDeviceName = resolveDeviceName;
        this.chord = chord;
        this.deviceId = NormalizeDeviceId(chord, deviceId);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public GlobalInputActionDefinition Definition { get; }

    public string DisplayName => Definition.DisplayName;

    public string MiningDisplayName => $"Mining rig {Definition.Action - GlobalInputAction.Track1 + 1}";

    public string Description => Definition.Description;

    public string DefaultChord =>
        string.IsNullOrEmpty(Definition.DefaultChord) ? "No default shortcut" : $"Default: {Definition.DefaultChord}";

    public string Chord
    {
        get => chord;
        set
        {
            string candidate = value?.Trim() ?? string.Empty;
            if (string.Equals(chord, candidate, StringComparison.Ordinal))
            {
                return;
            }

            string? normalized = string.Empty;
            if (candidate.Length > 0 && !InputChord.TryNormalize(candidate, out normalized))
            {
                chord = candidate;
                ValidationMessage = "Enter a keyboard shortcut or controller chord, or leave blank.";
                OnPropertyChanged();
                return;
            }

            chord = normalized;
            bool deviceCleared = !InputChord.IsSdlControllerChord(chord) && deviceId is not null;
            if (deviceCleared)
            {
                deviceId = null;
            }

            ValidationMessage = string.Empty;
            OnPropertyChanged();
            if (deviceCleared)
            {
                OnPropertyChanged(nameof(DeviceId));
            }

            OnPropertyChanged(nameof(DeviceLabel));
            OnPropertyChanged(nameof(HasDeviceLabel));
            save(this, chord, deviceId);
        }
    }

    public string? DeviceId
    {
        get => deviceId;
        set
        {
            string? normalized = NormalizeDeviceId(chord, value);
            if (string.Equals(deviceId, normalized, StringComparison.Ordinal))
            {
                return;
            }

            deviceId = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DeviceLabel));
            OnPropertyChanged(nameof(HasDeviceLabel));
            save(this, chord, deviceId);
        }
    }

    public string DeviceLabel
    {
        get
        {
            if (InputChord.IsVrControllerChord(chord))
            {
                return "Device: OpenXR VR controllers";
            }

            if (!InputChord.IsSdlControllerChord(chord))
            {
                return string.Empty;
            }

            if (string.IsNullOrWhiteSpace(deviceId))
            {
                return "Device: Any connected controller";
            }

            string? resolved = resolveDeviceName?.Invoke(deviceId);
            return $"Device: {(string.IsNullOrWhiteSpace(resolved) ? deviceId : resolved)}";
        }
    }

    public bool HasDeviceLabel => DeviceLabel.Length > 0;

    public string ValidationMessage
    {
        get => validationMessage;
        private set
        {
            if (string.Equals(validationMessage, value, StringComparison.Ordinal))
            {
                return;
            }

            validationMessage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasValidationError));
        }
    }

    public bool HasValidationError => ValidationMessage.Length > 0;

    internal void RefreshDeviceLabel()
    {
        OnPropertyChanged(nameof(DeviceLabel));
        OnPropertyChanged(nameof(HasDeviceLabel));
    }

    internal void Reset(string value)
    {
        chord = value;
        deviceId = null;
        ValidationMessage = string.Empty;
        OnPropertyChanged(nameof(Chord));
        OnPropertyChanged(nameof(DeviceId));
        OnPropertyChanged(nameof(DeviceLabel));
        OnPropertyChanged(nameof(HasDeviceLabel));
    }

    private static Action<InputBindingViewModel, string, string?> WrapSave(Action<InputBindingViewModel, string> save)
    {
        ArgumentNullException.ThrowIfNull(save);
        return (binding, value, _) => save(binding, value);
    }

    private static string? NormalizeDeviceId(string chord, string? deviceId) =>
        InputChord.IsSdlControllerChord(chord) && !string.IsNullOrWhiteSpace(deviceId) ? deviceId.Trim() : null;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
