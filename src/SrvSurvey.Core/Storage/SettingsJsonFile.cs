using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SrvSurvey.Core.Storage;

internal static class SettingsJsonFile
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathLocks = new(
        StringComparer.OrdinalIgnoreCase
    );

    public static async Task UpdateAsync(string path, Action<JsonObject> update, CancellationToken cancellationToken)
    {
        SemaphoreSlim saveLock = PathLocks.GetOrAdd(path, static _ => new SemaphoreSlim(1, 1));
        await saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            JsonObject root = File.Exists(path)
                ? await ReadObjectForUpdateAsync(path, cancellationToken).ConfigureAwait(false)
                : [];
            update(root);
            await AtomicFileWriter
                .WriteJsonAsync(path, root, StorageJsonOptions.Indented, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            saveLock.Release();
        }
    }

    private static async Task<JsonObject> ReadObjectForUpdateAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                16 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            );
            return await JsonNode.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false)
                    as JsonObject
                ?? throw new InvalidDataException(
                    "The settings file is malformed and was not overwritten: "
                        + $"{path} does not contain a JSON object."
                );
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The settings file is malformed and was not overwritten: " + exception.Message,
                exception
            );
        }
    }
}
