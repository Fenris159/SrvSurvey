using System.Collections.Frozen;
using System.Text.Json.Nodes;
using SrvSurvey.Desktop.Configuration;

namespace SrvSurvey.Desktop.Input;

public sealed record GlobalInputSettings(
    bool KeyboardEnabled,
    bool ControllerEnabled,
    string? ControllerDeviceId,
    IReadOnlyDictionary<GlobalInputAction, string> Bindings
)
{
    /// <summary>Keeps Automatic as the default for existing profiles while allowing a per-instance override.</summary>
    public KeyboardInputMode KeyboardSource { get; init; }

    /// <summary>Optional per-action SDL controller device IDs so chords from different sticks or pads do not collide.</summary>
    public IReadOnlyDictionary<GlobalInputAction, string> BindingDevices { get; init; } =
        FrozenDictionary<GlobalInputAction, string>.Empty;

    public static GlobalInputSettings Default { get; } =
        new(
            KeyboardEnabled: false,
            ControllerEnabled: false,
            ControllerDeviceId: null,
            GlobalInputActionCatalog.All.ToFrozenDictionary(
                definition => definition.Action,
                definition => definition.DefaultChord
            )
        );
}

public sealed class GlobalInputSettingsStore
{
    private readonly UiSettingsDocumentStore documentStore;

    public GlobalInputSettingsStore(string path)
    {
        documentStore = new UiSettingsDocumentStore(path);
    }

    /// <summary>Loads known input preferences while preserving defaults for missing or invalid values.</summary>
    public GlobalInputSettings Load()
    {
        JsonObject root = documentStore.Load();
        if (root["Input"] is not JsonObject input)
        {
            return GlobalInputSettings.Default;
        }

        var bindings = GlobalInputSettings.Default.Bindings.ToDictionary();
        if (input["Bindings"] is JsonObject storedBindings)
        {
            foreach (KeyValuePair<string, JsonNode?> entry in storedBindings)
            {
                if (
                    entry.Value is JsonValue value
                    && value.TryGetValue<string>(out string? chord)
                    && GlobalInputActionCatalog.TryGetByLegacyName(
                        entry.Key,
                        out GlobalInputActionDefinition? definition
                    )
                    && definition is not null
                )
                {
                    bindings[definition.Action] = chord;
                }
            }

            MigrateMiningBindings(storedBindings, bindings);
        }

        Dictionary<GlobalInputAction, string> bindingDevices = LoadBindingDevices(input, bindings);

        return new GlobalInputSettings(
            GetBoolean(input, "KeyboardEnabled"),
            GetBoolean(input, "ControllerEnabled"),
            GetString(input, "ControllerDeviceId"),
            bindings
        )
        {
            KeyboardSource =
                Enum.TryParse(GetString(input, "KeyboardSource"), out KeyboardInputMode mode) && Enum.IsDefined(mode)
                    ? mode
                    : KeyboardInputMode.Automatic,
            BindingDevices = bindingDevices,
        };
    }

    /// <summary>Updates this profile's input preferences without replacing other settings or future fields.</summary>
    public void Save(GlobalInputSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        documentStore.Update(root =>
        {
            var input = root["Input"] as JsonObject;
            if (input is null)
            {
                input = [];
                root["Input"] = input;
            }

            var bindings = input["Bindings"] as JsonObject;
            if (bindings is null)
            {
                bindings = [];
                input["Bindings"] = bindings;
            }

            foreach (GlobalInputActionDefinition definition in GlobalInputActionCatalog.All)
            {
                bindings[definition.LegacyName] =
                    settings.Bindings.GetValueOrDefault(definition.Action) ?? definition.DefaultChord;
            }

            for (int number = 1; number <= 6; number++)
            {
                bindings.Remove($"miningRig{number}");
            }

            SaveBindingDevices(input, settings);

            root["Version"] = 1;
            input["KeyboardEnabled"] = settings.KeyboardEnabled;
            input["KeyboardSource"] = settings.KeyboardSource.ToString();
            input["ControllerEnabled"] = settings.ControllerEnabled;
            input["ControllerDeviceId"] = settings.ControllerDeviceId;
        });
    }

    private static Dictionary<GlobalInputAction, string> LoadBindingDevices(
        JsonObject input,
        IReadOnlyDictionary<GlobalInputAction, string> bindings
    )
    {
        var result = new Dictionary<GlobalInputAction, string>();
        if (input["BindingDevices"] is not JsonObject storedDevices)
        {
            return result;
        }

        foreach (KeyValuePair<string, JsonNode?> entry in storedDevices)
        {
            if (
                entry.Value is JsonValue value
                && value.TryGetValue<string>(out string? deviceId)
                && !string.IsNullOrWhiteSpace(deviceId)
                && GlobalInputActionCatalog.TryGetByLegacyName(entry.Key, out GlobalInputActionDefinition? definition)
                && definition is not null
                && InputChord.IsSdlControllerChord(bindings.GetValueOrDefault(definition.Action))
            )
            {
                result[definition.Action] = deviceId;
            }
        }

        return result;
    }

    private static void SaveBindingDevices(JsonObject input, GlobalInputSettings settings)
    {
        var storedDevices = input["BindingDevices"] as JsonObject;
        if (storedDevices is null)
        {
            storedDevices = [];
            input["BindingDevices"] = storedDevices;
        }

        foreach (GlobalInputActionDefinition definition in GlobalInputActionCatalog.All)
        {
            string? chord = settings.Bindings.GetValueOrDefault(definition.Action);
            string? deviceId = settings.BindingDevices.GetValueOrDefault(definition.Action);
            if (!string.IsNullOrWhiteSpace(deviceId) && InputChord.IsSdlControllerChord(chord))
            {
                storedDevices[definition.LegacyName] = deviceId;
            }
            else
            {
                storedDevices.Remove(definition.LegacyName);
            }
        }
    }

    private static void MigrateMiningBindings(JsonObject storedBindings, Dictionary<GlobalInputAction, string> bindings)
    {
        for (int number = 1; number <= 6; number++)
        {
            GlobalInputAction action = GlobalInputAction.Track1 + number - 1;
            string defaultChord = GlobalInputActionCatalog.Get(action).DefaultChord;
            if (
                storedBindings[$"miningRig{number}"] is JsonValue value
                && value.TryGetValue<string>(out string? chord)
                && !string.Equals(chord, $"ALT {number}", StringComparison.OrdinalIgnoreCase)
                && string.Equals(bindings[action], defaultChord, StringComparison.OrdinalIgnoreCase)
            )
            {
                // Preserve a customized RC43 rig chord when the tracker still uses its default.
                // An explicit tracker customization wins if the old settings disagree.
                bindings[action] = chord;
            }
        }
    }

    private static bool GetBoolean(JsonObject root, string name)
    {
        return root[name] is JsonValue value && value.TryGetValue<bool>(out bool result) && result;
    }

    private static string? GetString(JsonObject root, string name)
    {
        return root[name] is JsonValue value && value.TryGetValue<string>(out string? result) ? result : null;
    }
}
