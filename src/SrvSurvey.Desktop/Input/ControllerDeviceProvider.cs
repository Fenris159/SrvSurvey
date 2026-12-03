using SDL3;

namespace SrvSurvey.Desktop.Input;

public interface IControllerDeviceProvider
{
    ControllerDeviceDiscoveryResult Discover();
}

public sealed record ControllerDeviceInfo(
    string Id,
    string Name,
    string Description,
    uint InstanceId,
    string? LegacyPathId = null
)
{
    public bool MatchesId(string? configuredId) =>
        !string.IsNullOrWhiteSpace(configuredId)
        && (
            string.Equals(Id, configuredId, StringComparison.Ordinal)
            || (
                !string.IsNullOrWhiteSpace(LegacyPathId)
                && string.Equals(LegacyPathId, configuredId, StringComparison.Ordinal)
            )
        );
}

public sealed record ControllerDeviceDiscoveryResult(IReadOnlyList<ControllerDeviceInfo> Devices, string? ErrorMessage)
{
    public bool IsAvailable => ErrorMessage is null;
}

public sealed class SdlControllerDeviceProvider : IControllerDeviceProvider
{
    private static readonly Lock SdlLifecycleLock = new();
    private const SDL.InitFlags InputSubsystems = SDL.InitFlags.Joystick | SDL.InitFlags.Gamepad;

    public ControllerDeviceDiscoveryResult Discover()
    {
        lock (SdlLifecycleLock)
        {
            bool initialized = false;
            try
            {
                initialized = SDL.InitSubSystem(InputSubsystems);
                if (!initialized)
                {
                    return Failure(SDL.GetError());
                }

                uint[] instanceIds = SDL.GetJoysticks(out _) ?? [];
                ControllerDeviceInfo[] devices = BuildDevices(instanceIds.Select(CreateDevice));
                return new ControllerDeviceDiscoveryResult(devices, ErrorMessage: null);
            }
            catch (Exception exception)
                when (exception
                        is DllNotFoundException
                            or EntryPointNotFoundException
                            or BadImageFormatException
                            or TypeInitializationException
                )
            {
                return Failure(exception.Message);
            }
            finally
            {
                if (initialized)
                {
                    SDL.QuitSubSystem(InputSubsystems);
                }
            }
        }
    }

    internal static bool IsVolatileLinuxDevicePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return path.StartsWith("/dev/input/event", StringComparison.Ordinal)
            || path.StartsWith("/dev/input/js", StringComparison.Ordinal);
    }

    public static string CreateStableId(string? path, ushort vendor, ushort product, ushort version, string name)
    {
        return !string.IsNullOrWhiteSpace(path) && !IsVolatileLinuxDevicePath(path)
            ? $"path:{path}"
            : $"usb:{vendor:x4}:{product:x4}:{version:x4}:{name}";
    }

    internal static ControllerDeviceInfo CreateDevice(uint instanceId)
    {
        string name = SDL.GetJoystickNameForID(instanceId) ?? $"Controller {instanceId}";
        string? path = SDL.GetJoystickPathForID(instanceId);
        ushort vendor = SDL.GetJoystickVendorForID(instanceId);
        ushort product = SDL.GetJoystickProductForID(instanceId);
        ushort version = SDL.GetJoystickProductVersionForID(instanceId);
        SDL.JoystickType type = SDL.GetJoystickTypeForID(instanceId);
        return CreateDevice(instanceId, name, path, vendor, product, version, type);
    }

    internal static ControllerDeviceInfo CreateDevice(
        uint instanceId,
        string name,
        string? path,
        ushort vendor,
        ushort product,
        ushort version,
        SDL.JoystickType type
    )
    {
        string description = vendor == 0 && product == 0 ? type.ToString() : $"{type} - USB {vendor:X4}:{product:X4}";
        string? legacyPathId = IsVolatileLinuxDevicePath(path) ? $"path:{path}" : null;
        return new ControllerDeviceInfo(
            CreateStableId(path, vendor, product, version, name),
            name,
            description,
            instanceId,
            legacyPathId
        );
    }

    internal static ControllerDeviceInfo[] BuildDevices(IEnumerable<ControllerDeviceInfo> rawDevices)
    {
        ControllerDeviceInfo[] ordered = rawDevices
            .OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(device => device.Id, StringComparer.Ordinal)
            .ThenBy(device => device.LegacyPathId, StringComparer.Ordinal)
            .ThenBy(device => device.InstanceId)
            .ToArray();
        return MakeDuplicatesDistinct(ordered);
    }

    internal static ControllerDeviceInfo? MatchDevice(IReadOnlyList<ControllerDeviceInfo> devices, string? configuredId)
    {
        if (string.IsNullOrWhiteSpace(configuredId))
        {
            return null;
        }

        return devices.FirstOrDefault(device => string.Equals(device.Id, configuredId, StringComparison.Ordinal))
            ?? devices.FirstOrDefault(device => device.MatchesId(configuredId));
    }

    private static ControllerDeviceInfo[] MakeDuplicatesDistinct(IReadOnlyList<ControllerDeviceInfo> devices)
    {
        var nameTotals = devices
            .GroupBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var idTotals = devices
            .GroupBy(device => device.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var nameOrdinals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var idOrdinals = new Dictionary<string, int>(StringComparer.Ordinal);
        return devices
            .Select(device =>
            {
                ControllerDeviceInfo updated = device;
                if (nameTotals[device.Name] > 1)
                {
                    int nameOrdinal = nameOrdinals.GetValueOrDefault(device.Name) + 1;
                    nameOrdinals[device.Name] = nameOrdinal;
                    updated = updated with { Name = $"{device.Name} ({nameOrdinal})" };
                }

                if (idTotals[device.Id] > 1)
                {
                    int idOrdinal = idOrdinals.GetValueOrDefault(device.Id) + 1;
                    idOrdinals[device.Id] = idOrdinal;
                    if (idOrdinal > 1)
                    {
                        updated = updated with { Id = $"{device.Id}#{idOrdinal}" };
                    }
                }

                return updated;
            })
            .ToArray();
    }

    private static ControllerDeviceDiscoveryResult Failure(string message)
    {
        return new ControllerDeviceDiscoveryResult(
            [],
            string.IsNullOrWhiteSpace(message)
                ? "SDL controller discovery failed."
                : $"SDL controller discovery failed: {message}"
        );
    }
}
