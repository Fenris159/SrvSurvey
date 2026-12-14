using System.Security.Cryptography;

namespace SrvSurvey.Core.Updates;

/// <summary>Shared sequential-read, SHA-256 verification, and best-effort cleanup helpers for release and reference updates.</summary>
internal static class UpdateFileHelpers
{
    public static FileStream OpenSequentialRead(string path) =>
        new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan
        );

    public static async Task<byte[]> ComputeSha256BytesAsync(string path, CancellationToken cancellationToken)
    {
        await using FileStream stream = OpenSequentialRead(path);
        return await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<string> ComputeSha256HexAsync(string path, CancellationToken cancellationToken)
    {
        byte[] hash = await ComputeSha256BytesAsync(path, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    public static bool HashesMatch(string left, string right)
    {
        try
        {
            return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(left), Convert.FromHexString(right));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static void DeleteFileIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public static void TryDeleteFile(string path)
    {
        try
        {
            DeleteFileIfExists(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Cleanup is best effort; retained files support recovery diagnostics.
        }
    }

    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Cleanup is best effort; a later run can remove stale update directories.
        }
    }
}
