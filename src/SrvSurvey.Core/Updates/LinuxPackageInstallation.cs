using System.Text.Json;

namespace SrvSurvey.Core.Updates;

public enum LinuxPackageManagerKind
{
    None,
    Deb,
    Aur,
}

public sealed record LinuxPackageInstallationInfo(
    LinuxPackageManagerKind PackageManager,
    string PackageName,
    string? LauncherPath
);

/// <summary>Detects system-managed Linux package installations (.deb and AUR) from their package marker.</summary>
public static class LinuxPackageInstallation
{
    public const string MetadataFileName = "linux-package-manager.json";

    public static LinuxPackageInstallationInfo? DetectCurrent() =>
        OperatingSystem.IsLinux() ? Detect(AppContext.BaseDirectory) : null;

    public static LinuxPackageInstallationInfo? Detect(string? installationDirectory)
    {
        if (string.IsNullOrWhiteSpace(installationDirectory))
        {
            return null;
        }

        string markerPath;
        try
        {
            markerPath = Path.Combine(Path.GetFullPath(installationDirectory), MetadataFileName);
        }
        catch (Exception exception)
            when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (!File.Exists(markerPath))
        {
            return null;
        }

        try
        {
            using FileStream stream = File.OpenRead(markerPath);
            using var document = JsonDocument.Parse(stream);
            return Parse(document.RootElement);
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or JsonException
                        or InvalidDataException
                        or ArgumentException
            )
        {
            return null;
        }
    }

    public static string? ResolvePreferredLauncherPath(
        string? appImagePath,
        string? installationDirectory = null,
        Func<string, bool>? fileExists = null
    )
    {
        if (!string.IsNullOrWhiteSpace(appImagePath))
        {
            return null;
        }

        LinuxPackageInstallationInfo? installation = Detect(installationDirectory ?? AppContext.BaseDirectory);
        if (installation?.LauncherPath is not { } launcherPath)
        {
            return null;
        }

        Func<string, bool> exists = fileExists ?? File.Exists;
        return exists(launcherPath) ? launcherPath : null;
    }

    private static LinuxPackageInstallationInfo? Parse(JsonElement root)
    {
        if (
            root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("schemaVersion", out JsonElement schemaProperty)
            || !schemaProperty.TryGetInt32(out int schemaVersion)
            || schemaVersion != 1
        )
        {
            return null;
        }

        LinuxPackageManagerKind packageManager = ReadOptionalString(root, "packageManager") switch
        {
            "deb" => LinuxPackageManagerKind.Deb,
            "aur" => LinuxPackageManagerKind.Aur,
            _ => LinuxPackageManagerKind.None,
        };
        string? packageName = ReadOptionalString(root, "packageName");
        if (packageManager == LinuxPackageManagerKind.None || string.IsNullOrWhiteSpace(packageName))
        {
            return null;
        }

        string? launcherPath = ValidateLauncherPath(ReadOptionalString(root, "launcherPath"));
        return new LinuxPackageInstallationInfo(packageManager, packageName.Trim(), launcherPath);
    }

    private static string? ValidateLauncherPath(string? launcherPath)
    {
        if (string.IsNullOrWhiteSpace(launcherPath))
        {
            return null;
        }

        string trimmed = launcherPath.Trim();
        if (
            trimmed.Contains('\r')
            || trimmed.Contains('\n')
            || trimmed.Contains('\0')
            || !Path.IsPathFullyQualified(trimmed)
        )
        {
            return null;
        }

        return trimmed;
    }

    private static string? ReadOptionalString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out JsonElement property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
}
