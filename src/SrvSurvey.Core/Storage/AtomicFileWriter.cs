using System.Text.Json;

namespace SrvSurvey.Core.Storage;

internal static class AtomicFileWriter
{
    private const int DefaultBufferSize = 16 * 1024;

    public static Task WriteJsonAsync<T>(
        string path,
        T value,
        JsonSerializerOptions? options = null,
        CancellationToken cancellationToken = default
    ) => WriteJsonAsync(path, value, options, writeThrough: false, cancellationToken);

    public static async Task WriteJsonAsync<T>(
        string path,
        T value,
        JsonSerializerOptions? options,
        bool writeThrough,
        CancellationToken cancellationToken = default
    )
    {
        EnsureParentDirectory(path);
        string temporaryPath = CreateTemporaryPath(path);
        try
        {
            FileOptions fileOptions = writeThrough
                ? FileOptions.Asynchronous | FileOptions.WriteThrough
                : FileOptions.Asynchronous;
            await using (
                var stream = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    DefaultBufferSize,
                    fileOptions
                )
            )
            {
                await JsonSerializer.SerializeAsync(stream, value, options, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public static void WriteAllText(string path, string content)
    {
        EnsureParentDirectory(path);
        string temporaryPath = CreateTemporaryPath(path);
        try
        {
            File.WriteAllText(temporaryPath, content);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public static async Task WriteAllTextAsync(
        string path,
        string content,
        CancellationToken cancellationToken = default
    )
    {
        EnsureParentDirectory(path);
        string temporaryPath = CreateTemporaryPath(path);
        try
        {
            await File.WriteAllTextAsync(temporaryPath, content, cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public static void WriteAllBytes(string path, byte[] bytes)
    {
        EnsureParentDirectory(path);
        string temporaryPath = CreateTemporaryPath(path);
        try
        {
            File.WriteAllBytes(temporaryPath, bytes);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public static async Task WriteAllBytesAsync(
        string path,
        byte[] bytes,
        CancellationToken cancellationToken = default
    )
    {
        EnsureParentDirectory(path);
        string temporaryPath = CreateTemporaryPath(path);
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, bytes, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public static string CreateTemporaryPath(string path)
    {
        return $"{path}.{Guid.NewGuid():N}.tmp";
    }

    private static void EnsureParentDirectory(string path)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
        }
    }
}
