using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using SrvSurvey.Core.Updates;
using SrvSurvey.Desktop.Platform;

namespace SrvSurvey.Desktop.Tests.Platform;

public sealed class DebianPackageUpdateInstallerTests : IDisposable
{
    private readonly string tempDir = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-deb-installer-tests-{Guid.NewGuid():N}"
    );

    public DebianPackageUpdateInstallerTests()
    {
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void IsSupportedRequiresLinuxWithPkexecAndAptGet()
    {
        Assert.True(
            new DebianPackageUpdateInstaller(
                isLinux: true,
                "/usr/bin/pkexec",
                "/usr/bin/apt-get",
                _ => true,
                (_, _) => Task.FromResult((0, string.Empty))
            ).IsSupported
        );
        Assert.False(
            new DebianPackageUpdateInstaller(
                isLinux: false,
                "/usr/bin/pkexec",
                "/usr/bin/apt-get",
                _ => true,
                (_, _) => Task.FromResult((0, string.Empty))
            ).IsSupported
        );
        Assert.False(
            new DebianPackageUpdateInstaller(
                isLinux: true,
                "/usr/bin/pkexec",
                "/usr/bin/apt-get",
                path => path != "/usr/bin/pkexec",
                (_, _) => Task.FromResult((0, string.Empty))
            ).IsSupported
        );
        Assert.False(
            new DebianPackageUpdateInstaller(
                isLinux: true,
                "/usr/bin/pkexec",
                "/usr/bin/apt-get",
                path => path != "/usr/bin/apt-get",
                (_, _) => Task.FromResult((0, string.Empty))
            ).IsSupported
        );
    }

    [Fact]
    public async Task InstallAsyncValidatesArchiveAndInterpretsExitCodes()
    {
        string debPath = Path.Combine(tempDir, "SrvSurvey-XP-2.1.3.0-amd64.deb");
        byte[] content = "!<arch>\nvalid-debian-payload"u8.ToArray();
        await File.WriteAllBytesAsync(debPath, content);
        string sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

        ProcessStartInfo? captured = null;
        var okInstaller = new DebianPackageUpdateInstaller(
            isLinux: true,
            "/usr/bin/pkexec",
            "/usr/bin/apt-get",
            _ => true,
            (info, _) =>
            {
                captured = info;
                return Task.FromResult((0, string.Empty));
            }
        );

        DebianPackageInstallResult ok = await okInstaller.InstallAsync(debPath, sha256);
        Assert.Equal(DebianPackageInstallStatus.Installed, ok.Status);
        Assert.NotNull(captured);
        Assert.Equal("/usr/bin/pkexec", captured.FileName);
        Assert.Equal(
            [
                "/usr/bin/apt-get",
                "install",
                "--yes",
                "-o",
                "Dpkg::Options::=--force-confdef",
                "-o",
                "Dpkg::Options::=--force-confold",
                "--",
                debPath,
            ],
            captured.ArgumentList
        );

        var cancelInstaller = new DebianPackageUpdateInstaller(
            isLinux: true,
            "/usr/bin/pkexec",
            "/usr/bin/apt-get",
            _ => true,
            (_, _) => Task.FromResult((126, "Error executing command as another user: Request dismissed"))
        );
        DebianPackageInstallResult canceled = await cancelInstaller.InstallAsync(debPath, sha256);
        Assert.Equal(DebianPackageInstallStatus.Canceled, canceled.Status);
        Assert.Contains("canceled", canceled.Error, StringComparison.OrdinalIgnoreCase);

        var failInstaller = new DebianPackageUpdateInstaller(
            isLinux: true,
            "/usr/bin/pkexec",
            "/usr/bin/apt-get",
            _ => true,
            (_, _) => Task.FromResult((100, "E: Unable to acquire the dpkg frontend lock"))
        );
        DebianPackageInstallResult failed = await failInstaller.InstallAsync(debPath, sha256);
        Assert.Equal(DebianPackageInstallStatus.Failed, failed.Status);
        Assert.Contains("dpkg frontend lock", failed.Error);

        var win32Installer = new DebianPackageUpdateInstaller(
            isLinux: true,
            "/usr/bin/pkexec",
            "/usr/bin/apt-get",
            _ => true,
            (_, _) => Task.FromException<(int, string)>(new Win32Exception("missing binary"))
        );
        DebianPackageInstallResult launchFailed = await win32Installer.InstallAsync(debPath, sha256);
        Assert.Equal(DebianPackageInstallStatus.Failed, launchFailed.Status);
        Assert.Contains("could not start", launchFailed.Error);

        var unsupportedInstaller = new DebianPackageUpdateInstaller(
            isLinux: false,
            "/usr/bin/pkexec",
            "/usr/bin/apt-get",
            _ => true,
            (_, _) => Task.FromResult((0, string.Empty))
        );
        DebianPackageInstallResult unsupported = await unsupportedInstaller.InstallAsync(debPath, sha256);
        Assert.Equal(DebianPackageInstallStatus.Failed, unsupported.Status);
    }

    [Fact]
    public async Task ValidateDebianPackageRejectsMissingInvalidHeaderOrMismatchedSha()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            DebianPackageUpdateInstaller.ValidateDebianPackageAsync(
                Path.Combine(tempDir, "missing.deb"),
                new string('a', 64),
                CancellationToken.None
            )
        );

        string notArPath = Path.Combine(tempDir, "bad.deb");
        await File.WriteAllBytesAsync(notArPath, "not-an-ar-archive"u8.ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            DebianPackageUpdateInstaller.ValidateDebianPackageAsync(
                notArPath,
                new string('a', 64),
                CancellationToken.None
            )
        );

        string wrongHashPath = Path.Combine(tempDir, "wrong-hash.deb");
        await File.WriteAllBytesAsync(wrongHashPath, "!<arch>\npayload"u8.ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            DebianPackageUpdateInstaller.ValidateDebianPackageAsync(
                wrongHashPath,
                new string('f', 64),
                CancellationToken.None
            )
        );
    }

    [Fact]
    public void ApplicationRestartServiceUsesPackageLauncherForManagedLinuxInstallations()
    {
        string launcher = Path.Combine(tempDir, "srvsurvey");
        File.WriteAllText(launcher, "#!/bin/sh\n");
        File.WriteAllText(
            Path.Combine(tempDir, LinuxPackageInstallation.MetadataFileName),
            $$"""
            {
              "schemaVersion": 1,
              "packageManager": "deb",
              "packageName": "srvsurvey",
              "launcherPath": "{{launcher.Replace("\\", "\\\\", StringComparison.Ordinal)}}"
            }
            """
        );

        string resolved = ApplicationRestartService.ResolveLauncherPath(
            Path.Combine(tempDir, "SrvSurvey.Desktop"),
            appImagePath: null,
            isLinux: true,
            File.Exists,
            tempDir
        );
        Assert.Equal(Path.GetFullPath(launcher), resolved);

        string appImage = Path.Combine(tempDir, "SrvSurvey.AppImage");
        File.WriteAllText(appImage, "appimage");
        string resolvedAppImage = ApplicationRestartService.ResolveLauncherPath(
            Path.Combine(tempDir, "SrvSurvey.Desktop"),
            appImagePath: appImage,
            isLinux: true,
            File.Exists,
            tempDir
        );
        Assert.Equal(Path.GetFullPath(appImage), resolvedAppImage);
    }
}
