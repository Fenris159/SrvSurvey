using SDL3;
using SrvSurvey.Desktop.Localization;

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
    string? LegacyPathId = null,
    string? FallbackId = null,
    string? PreservedUniqueId = null
)
{
    public bool MatchesLegacyPathId(string? configuredId) =>
        !string.IsNullOrWhiteSpace(configuredId)
        && !string.IsNullOrWhiteSpace(LegacyPathId)
        && string.Equals(LegacyPathId, configuredId, StringComparison.Ordinal);

    public bool MatchesFallbackId(string? configuredId) =>
        !string.IsNullOrWhiteSpace(configuredId)
        && !string.IsNullOrWhiteSpace(FallbackId)
        && (
            string.Equals(FallbackId, configuredId, StringComparison.Ordinal)
            || (
                FallbackId.Contains("#instance=", StringComparison.Ordinal)
                && string.Equals(
                    FallbackId.Replace("#instance=", ":instance=", StringComparison.Ordinal),
                    configuredId,
                    StringComparison.Ordinal
                )
            )
        );

    public bool MatchesPreservedUniqueId(string? configuredId) =>
        !string.IsNullOrWhiteSpace(configuredId)
        && !string.IsNullOrWhiteSpace(PreservedUniqueId)
        && string.Equals(PreservedUniqueId, configuredId, StringComparison.Ordinal);

    public bool MatchesId(string? configuredId) =>
        !string.IsNullOrWhiteSpace(configuredId)
        && (
            string.Equals(Id, configuredId, StringComparison.Ordinal)
            || MatchesFallbackId(configuredId)
            || MatchesLegacyPathId(configuredId)
            || MatchesPreservedUniqueId(configuredId)
        );
}

public sealed record ControllerDeviceDiscoveryResult(IReadOnlyList<ControllerDeviceInfo> Devices, string? ErrorMessage)
{
    public bool IsAvailable => ErrorMessage is null;
}

public sealed class SdlControllerDeviceProvider : IControllerDeviceProvider
{
    public const string AllControllersId = "*";

    private static readonly Lock SdlLifecycleLock = new();
    private const SDL.InitFlags InputSubsystems = SDL.InitFlags.Joystick | SDL.InitFlags.Gamepad;

    public static bool IsAllControllersSelection(string? deviceId) =>
        string.Equals(deviceId, AllControllersId, StringComparison.Ordinal);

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

    public static string CreateStableId(
        string? path,
        ushort vendor,
        ushort product,
        ushort version,
        string name,
        string? persistentDiscriminator = null
    )
    {
        if (!string.IsNullOrWhiteSpace(path) && !IsVolatileLinuxDevicePath(path))
        {
            return $"path:{path}";
        }

        string hardwareId = $"usb:{vendor:x4}:{product:x4}:{version:x4}:{name}";
        return string.IsNullOrWhiteSpace(persistentDiscriminator)
            ? hardwareId
            : $"{hardwareId}:{persistentDiscriminator.Trim()}";
    }

    private const string SysfsDeviceUniqSuffix = "/device/uniq";
    private const string SysfsDevicePhysSuffix = "/device/phys";

    internal static string? TryReadLinuxPersistentDiscriminator(
        string? path,
        string sysfsInputRoot = "/sys/class/input"
    )
    {
        if (!IsVolatileLinuxDevicePath(path))
        {
            return null;
        }

        string nodeName = Path.GetFileName(path!);
        if (!IsSafeLinuxInputNodeName(nodeName))
        {
            return null;
        }

        string nodeDirectory = Path.Combine(sysfsInputRoot, nodeName);
        string? uniqueId = TryReadTrimmedSysfsAttribute($"{nodeDirectory}{SysfsDeviceUniqSuffix}");
        if (!string.IsNullOrWhiteSpace(uniqueId))
        {
            return $"uniq={uniqueId}";
        }

        string? physicalPath = TryReadTrimmedSysfsAttribute($"{nodeDirectory}{SysfsDevicePhysSuffix}");
        return string.IsNullOrWhiteSpace(physicalPath) ? null : $"phys={physicalPath}";
    }

    internal readonly record struct ControllerHardwareIdentity(
        ushort Vendor,
        ushort Product,
        ushort Version,
        string? PersistentDiscriminator = null
    );

    internal static ControllerDeviceInfo CreateDevice(uint instanceId)
    {
        string name = SDL.GetJoystickNameForID(instanceId) ?? $"Controller {instanceId}";
        string? path = SDL.GetJoystickPathForID(instanceId);
        ushort vendor = SDL.GetJoystickVendorForID(instanceId);
        ushort product = SDL.GetJoystickProductForID(instanceId);
        ushort version = SDL.GetJoystickProductVersionForID(instanceId);
        SDL.JoystickType type = SDL.GetJoystickTypeForID(instanceId);
        string? persistentDiscriminator = OperatingSystem.IsLinux() ? TryReadLinuxPersistentDiscriminator(path) : null;
        return CreateDevice(
            instanceId,
            name,
            path,
            type,
            new ControllerHardwareIdentity(vendor, product, version, persistentDiscriminator)
        );
    }

    internal static ControllerDeviceInfo CreateDevice(
        uint instanceId,
        string name,
        string? path,
        SDL.JoystickType type,
        ControllerHardwareIdentity hardware
    )
    {
        string description =
            hardware.Vendor == 0 && hardware.Product == 0
                ? LocalizationCatalog.TranslateLabel(type.ToString())
                : $"{LocalizationCatalog.TranslateLabel(type.ToString())} - USB {hardware.Vendor:X4}:{hardware.Product:X4}";
        string stableId = CreateStableId(
            path,
            hardware.Vendor,
            hardware.Product,
            hardware.Version,
            name,
            hardware.PersistentDiscriminator
        );
        string? legacyPathId = IsVolatileLinuxDevicePath(path) ? $"path:{path}" : null;
        string? fallbackId = CreateFallbackId(stableId, path, instanceId);
        return new ControllerDeviceInfo(stableId, name, description, instanceId, legacyPathId, fallbackId);
    }

    internal static ControllerDeviceInfo[] BuildDevices(IEnumerable<ControllerDeviceInfo> rawDevices)
    {
        ControllerDeviceInfo[] ordered = rawDevices
            .OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(device => device.Id, StringComparer.Ordinal)
            .ThenBy(device => device.FallbackId, StringComparer.Ordinal)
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
            ?? devices.FirstOrDefault(device => device.MatchesFallbackId(configuredId))
            ?? devices.FirstOrDefault(device => device.MatchesLegacyPathId(configuredId));
    }

    private static ControllerDeviceInfo[] MakeDuplicatesDistinct(IReadOnlyList<ControllerDeviceInfo> devices)
    {
        var nameTotals = devices
            .GroupBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var idTotals = devices
            .GroupBy(device => device.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var fallbackTotals = devices
            .Where(device => !string.IsNullOrWhiteSpace(device.FallbackId))
            .GroupBy(device => device.FallbackId!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var nameOrdinals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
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
                    string fallbackId =
                        !string.IsNullOrWhiteSpace(device.FallbackId)
                        && fallbackTotals.GetValueOrDefault(device.FallbackId) == 1
                            ? device.FallbackId
                            : BuildInstanceFallbackId(device.Id, device.InstanceId);
                    updated = updated with { Id = fallbackId, FallbackId = fallbackId };
                }

                return updated;
            })
            .ToArray();
    }

    private static string? CreateFallbackId(string stableId, string? path, uint instanceId)
    {
        if (!string.IsNullOrWhiteSpace(path) && !IsVolatileLinuxDevicePath(path))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            string pathSuffix = $"#path={path}";
            return $"{stableId}{pathSuffix}";
        }

        return BuildInstanceFallbackId(stableId, instanceId);
    }

    private static string BuildInstanceFallbackId(string baseId, uint instanceId)
    {
        string instanceSuffix = $"#instance={instanceId}";
        return $"{baseId}{instanceSuffix}";
    }

    private static bool IsSafeLinuxInputNodeName(string nodeName) =>
        !string.IsNullOrEmpty(nodeName) && nodeName.All(char.IsAsciiLetterOrDigit);

    private static string? TryReadTrimmedSysfsAttribute(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            string text = File.ReadAllText(path).Trim();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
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
