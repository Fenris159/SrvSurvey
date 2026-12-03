using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;

namespace SrvSurvey.Desktop.Platform;

internal enum DebianPackageInstallStatus
{
    Installed,
    Canceled,
    Failed,
}

internal sealed record DebianPackageInstallResult(DebianPackageInstallStatus Status, string? Error = null);

internal interface IDebianPackageUpdateInstaller
{
    bool IsSupported { get; }

    Task<DebianPackageInstallResult> InstallAsync(
        string packagePath,
        string expectedSha256,
        CancellationToken cancellationToken = default
    );
}

/// <summary>Installs a SHA-256 verified Debian package via pkexec and apt-get without running managed code as root.</summary>
internal sealed class DebianPackageUpdateInstaller : IDebianPackageUpdateInstaller
{
    internal const string DefaultPkexecPath = "/usr/bin/pkexec";
    internal const string DefaultAptGetPath = "/usr/bin/apt-get";
    private const int PkexecDismissedExitCode = 126;
    private const int PkexecNotAuthorizedExitCode = 127;
    private static readonly byte[] DebianArchiveHeader = "!<arch>\n"u8.ToArray();

    private readonly bool isLinux;
    private readonly string pkexecPath;
    private readonly string aptGetPath;
    private readonly Func<string, bool> fileExists;
    private readonly Func<ProcessStartInfo, CancellationToken, Task<(int ExitCode, string StdErr)>> runProcess;

    public DebianPackageUpdateInstaller()
        : this(OperatingSystem.IsLinux(), DefaultPkexecPath, DefaultAptGetPath, File.Exists, RunProcessAsync) { }

    internal DebianPackageUpdateInstaller(
        bool isLinux,
        string pkexecPath,
        string aptGetPath,
        Func<string, bool> fileExists,
        Func<ProcessStartInfo, CancellationToken, Task<(int ExitCode, string StdErr)>> runProcess
    )
    {
        this.isLinux = isLinux;
        this.pkexecPath = pkexecPath ?? throw new ArgumentNullException(nameof(pkexecPath));
        this.aptGetPath = aptGetPath ?? throw new ArgumentNullException(nameof(aptGetPath));
        this.fileExists = fileExists ?? throw new ArgumentNullException(nameof(fileExists));
        this.runProcess = runProcess ?? throw new ArgumentNullException(nameof(runProcess));
    }

    public bool IsSupported => isLinux && fileExists(pkexecPath) && fileExists(aptGetPath);

    public static bool IsAvailableOnSystem() =>
        OperatingSystem.IsLinux() && File.Exists(DefaultPkexecPath) && File.Exists(DefaultAptGetPath);

    public async Task<DebianPackageInstallResult> InstallAsync(
        string packagePath,
        string expectedSha256,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedSha256);
        if (!IsSupported)
        {
            return new DebianPackageInstallResult(
                DebianPackageInstallStatus.Failed,
                "Elevated Debian package installation requires pkexec and apt-get."
            );
        }

        string fullPath = Path.GetFullPath(packagePath);
        await ValidateDebianPackageAsync(fullPath, expectedSha256, cancellationToken).ConfigureAwait(false);
        ProcessStartInfo startInfo = CreateInstallStartInfo(pkexecPath, aptGetPath, fullPath);
        try
        {
            (int exitCode, string stderr) = await runProcess(startInfo, cancellationToken).ConfigureAwait(false);
            return InterpretExitCode(exitCode, stderr);
        }
        catch (Win32Exception exception)
        {
            return new DebianPackageInstallResult(
                DebianPackageInstallStatus.Failed,
                "The Debian package installer could not start: " + exception.Message
            );
        }
    }

    internal static ProcessStartInfo CreateInstallStartInfo(string pkexecPath, string aptGetPath, string fullPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = pkexecPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add(aptGetPath);
        startInfo.ArgumentList.Add("install");
        startInfo.ArgumentList.Add("--yes");
        startInfo.ArgumentList.Add("-o");
        startInfo.ArgumentList.Add("Dpkg::Options::=--force-confdef");
        startInfo.ArgumentList.Add("-o");
        startInfo.ArgumentList.Add("Dpkg::Options::=--force-confold");
        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add(fullPath);
        return startInfo;
    }

    internal static DebianPackageInstallResult InterpretExitCode(int exitCode, string? stderr)
    {
        if (exitCode == 0)
        {
            return new DebianPackageInstallResult(DebianPackageInstallStatus.Installed);
        }

        if (exitCode is PkexecDismissedExitCode or PkexecNotAuthorizedExitCode)
        {
            return new DebianPackageInstallResult(
                DebianPackageInstallStatus.Canceled,
                "Administrator authorization was canceled."
            );
        }

        string detail = string.IsNullOrWhiteSpace(stderr) ? $"apt-get exited with code {exitCode}." : stderr.Trim();
        return new DebianPackageInstallResult(
            DebianPackageInstallStatus.Failed,
            "Debian package installation failed: " + detail
        );
    }

    internal static async Task ValidateDebianPackageAsync(
        string fullPath,
        string expectedSha256,
        CancellationToken cancellationToken
    )
    {
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("The downloaded Debian package was not found.", fullPath);
        }

        var fileInfo = new FileInfo(fullPath);
        if (fileInfo.LinkTarget is not null)
        {
            throw new InvalidDataException("The downloaded Debian package cannot be a symbolic link.");
        }

        await using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );
        byte[] header = new byte[DebianArchiveHeader.Length];
        int headerRead = await stream.ReadAsync(header, cancellationToken).ConfigureAwait(false);
        if (headerRead != DebianArchiveHeader.Length || !header.AsSpan().SequenceEqual(DebianArchiveHeader))
        {
            throw new InvalidDataException("The downloaded file is not a valid Debian (.deb) archive.");
        }

        stream.Position = 0;
        byte[] hashBytes = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        string actualSha256 = Convert.ToHexString(hashBytes).ToLowerInvariant();
        if (!string.Equals(actualSha256, expectedSha256.Trim().ToLowerInvariant(), StringComparison.Ordinal))
        {
            throw new InvalidDataException("The downloaded Debian package SHA-256 did not match the release index.");
        }
    }

    private static async Task<(int ExitCode, string StdErr)> RunProcessAsync(
        ProcessStartInfo startInfo,
        CancellationToken cancellationToken
    )
    {
        using Process process =
            Process.Start(startInfo)
            ?? throw new InvalidOperationException("The Debian package installer process did not start.");
        process.StandardInput.Close();
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        _ = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);
        return (process.ExitCode, stderr);
    }
}
