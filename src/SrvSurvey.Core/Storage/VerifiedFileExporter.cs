using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;

namespace SrvSurvey.Core.Storage;

internal static class VerifiedFileExporter
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathLocks = new(
        StringComparer.OrdinalIgnoreCase
    );

    public static async Task<VerifiedFileExportResult> ExportAsync(
        string path,
        byte[] payload,
        Action<byte[]> validatePayload,
        string label,
        Func<string, Task>? beforeActivation,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string targetPath = Path.GetFullPath(path);
        if (string.IsNullOrWhiteSpace(Path.GetFileName(targetPath)))
        {
            throw new ArgumentException($"A {label} export file is required.", nameof(path));
        }

        SemaphoreSlim pathLock = PathLocks.GetOrAdd(targetPath, static _ => new SemaphoreSlim(1, 1));
        await pathLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ExportLockedAsync(
                    targetPath,
                    payload,
                    validatePayload,
                    label,
                    beforeActivation,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        finally
        {
            pathLock.Release();
        }
    }

    private static async Task<VerifiedFileExportResult> ExportLockedAsync(
        string targetPath,
        byte[] payload,
        Action<byte[]> validatePayload,
        string label,
        Func<string, Task>? beforeActivation,
        CancellationToken cancellationToken
    )
    {
        string directory =
            Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException($"The {label} export has no parent directory.");
        Directory.CreateDirectory(directory);
        RejectReparsePoint(targetPath, label);
        FileFingerprint? original = await CaptureAsync(targetPath, label, cancellationToken).ConfigureAwait(false);
        string expectedHash = Convert.ToHexString(SHA256.HashData(payload));
        string temporaryPath = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        string? backupPath = null;
        bool activated = false;
        try
        {
            await WriteNewFileAsync(temporaryPath, payload, cancellationToken).ConfigureAwait(false);
            await ValidateFileAsync(temporaryPath, expectedHash, validatePayload, label, cancellationToken)
                .ConfigureAwait(false);
            EnsureUnchanged(
                original,
                await CaptureAsync(targetPath, label, cancellationToken).ConfigureAwait(false),
                label
            );
            if (original is not null)
            {
                backupPath = CreateBackupPath(targetPath);
                File.Copy(targetPath, backupPath, overwrite: false);
                EnsureUnchanged(
                    original,
                    await CaptureAsync(backupPath, label, cancellationToken).ConfigureAwait(false),
                    label
                );
            }

            if (beforeActivation is not null)
            {
                await beforeActivation(targetPath).ConfigureAwait(false);
            }

            EnsureUnchanged(
                original,
                await CaptureAsync(targetPath, label, cancellationToken).ConfigureAwait(false),
                label
            );
            File.Move(temporaryPath, targetPath, overwrite: true);
            activated = true;
            await ValidateFileAsync(targetPath, expectedHash, validatePayload, label, cancellationToken)
                .ConfigureAwait(false);
            return new VerifiedFileExportResult(targetPath, backupPath, payload.LongLength, expectedHash);
        }
        catch
        {
            if (activated)
            {
                await RestoreAsync(targetPath, backupPath, original, label, cancellationToken).ConfigureAwait(false);
            }

            throw;
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    private static async Task WriteNewFileAsync(string path, byte[] payload, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.WriteThrough
        );
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    private static async Task ValidateFileAsync(
        string path,
        string expectedHash,
        Action<byte[]> validatePayload,
        string label,
        CancellationToken cancellationToken
    )
    {
        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        string actualHash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!string.Equals(actualHash, expectedHash, StringComparison.Ordinal))
        {
            throw new IOException($"The {label} export checksum did not match the staged data.");
        }

        validatePayload(bytes);
    }

    private static async Task<FileFingerprint?> CaptureAsync(
        string path,
        string label,
        CancellationToken cancellationToken
    )
    {
        if (!File.Exists(path))
        {
            return null;
        }

        RejectReparsePoint(path, label);
        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return new FileFingerprint(bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    private static void EnsureUnchanged(FileFingerprint? expected, FileFingerprint? actual, string label)
    {
        if (expected != actual)
        {
            throw new IOException(
                $"The {label} destination changed during export. The newer file was not overwritten."
            );
        }
    }

    private static async Task RestoreAsync(
        string targetPath,
        string? backupPath,
        FileFingerprint? original,
        string label,
        CancellationToken cancellationToken
    )
    {
        if (original is null)
        {
            TryDelete(targetPath);
            return;
        }

        if (backupPath is null || !File.Exists(backupPath))
        {
            throw new IOException($"The {label} export failed and its verified backup is unavailable.");
        }

        File.Copy(backupPath, targetPath, overwrite: true);
        EnsureUnchanged(
            original,
            await CaptureAsync(targetPath, label, cancellationToken).ConfigureAwait(false),
            label
        );
    }

    private static string CreateBackupPath(string targetPath)
    {
        string timestamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
        string candidate = $"{targetPath}.backup-{timestamp}";
        int suffix = 1;
        while (File.Exists(candidate))
        {
            candidate = $"{targetPath}.backup-{timestamp}-{suffix++}";
        }

        return candidate;
    }

    private static void RejectReparsePoint(string path, string label)
    {
        StoragePathGuard.RejectReparsePoint(
            path,
            $"The {label} export cannot replace a symbolic link or reparse point.",
            throwIoException: true
        );
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Cleanup is best effort; a retained temporary file is harmless.
        }
    }

    private sealed record FileFingerprint(long Size, string Sha256);
}

internal sealed record VerifiedFileExportResult(string Path, string? BackupPath, long Size, string Sha256);
