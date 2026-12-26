using System.Globalization;
using System.Text.Json;
using SrvSurvey.Core.Storage;

namespace SrvSurvey.Core.Search;

public sealed class LegacySystemDataReader(string dataDirectory) : IBoxelLocalSystemReader
{
    private readonly string dataDirectory = GetFullPath(dataDirectory);

    public Task<LegacySystemDataReadResult> ReadAsync(
        string frontierId,
        BoxelAddress boxel,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(boxel);
        return ReadDirectoryAsync(frontierId, boxel, cancellationToken);
    }

    public Task<LegacySystemDataReadResult> ReadAllAsync(
        string frontierId,
        CancellationToken cancellationToken = default
    )
    {
        return ReadDirectoryAsync(frontierId, boxelFilter: null, cancellationToken);
    }

    private async Task<LegacySystemDataReadResult> ReadDirectoryAsync(
        string frontierId,
        BoxelAddress? boxelFilter,
        CancellationToken cancellationToken
    )
    {
        StoragePathGuard.ValidateFrontierId(frontierId);
        string systemDirectory = Path.Combine(dataDirectory, "systems", frontierId);
        if (!Directory.Exists(systemDirectory))
        {
            return LegacySystemDataReadResult.Empty;
        }

        string? safePrefix = boxelFilter is null
            ? null
            : LegacySystemDataFileStore.MakeSafeFileName(boxelFilter.Prefix);
        var systems = new List<BoxelSystemObservation>();
        var errors = new List<string>();
        foreach (string path in Directory.EnumerateFiles(systemDirectory, "*.json", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (boxelFilter is not null && !CouldMatchBoxel(path, safePrefix!, boxelFilter.Prefix))
            {
                continue;
            }

            LegacySystemData? data = await ReadSystemAsync(path, errors, cancellationToken).ConfigureAwait(false);
            bool resolved = BoxelAddress.TryResolveSearchSystem(
                data?.Name,
                data?.Address ?? 0,
                out BoxelAddress? systemBoxel
            );
            if (
                data is null
                || !resolved
                || systemBoxel is null
                || (boxelFilter is not null && !IsInBoxel(systemBoxel, boxelFilter))
            )
            {
                continue;
            }

            systems.Add(
                new BoxelSystemObservation(
                    systemBoxel,
                    GetCoordinate(data.StarPos),
                    data.LastVisited,
                    null,
                    false,
                    data.FssAllBodies
                )
            );
        }

        return new LegacySystemDataReadResult(
            systems
                .OrderBy(system => system.Boxel.Prefix, StringComparer.Ordinal)
                .ThenBy(system => system.Boxel.N2)
                .ToArray(),
            errors
        );
    }

    private static bool CouldMatchBoxel(string path, string safePrefix, string boxelPrefix)
    {
        ReadOnlySpan<char> fileName = Path.GetFileNameWithoutExtension(path.AsSpan());
        if (fileName.StartsWith(safePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        int separator = fileName.LastIndexOf('_');
        return separator >= 0
            && long.TryParse(
                fileName[(separator + 1)..],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out long address
            )
            && HasAddressInBoxel(address, boxelPrefix);
    }

    // Systems in a named sector keep that sector's name, so their id64 can place them in a procedural boxel.
    private static bool IsInBoxel(BoxelAddress system, BoxelAddress boxel)
    {
        return string.Equals(system.Prefix, boxel.Prefix, StringComparison.Ordinal)
            || HasAddressInBoxel(system.SystemAddress, boxel.Prefix);
    }

    private static bool HasAddressInBoxel(long address, string boxelPrefix)
    {
        return BoxelAddress.TryFromSystemAddress(address, null, out BoxelAddress? decoded)
            && string.Equals(decoded!.Prefix, boxelPrefix, StringComparison.Ordinal);
    }

    private static async Task<LegacySystemData?> ReadSystemAsync(
        string path,
        List<string> errors,
        CancellationToken cancellationToken
    )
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
            return await JsonSerializer
                .DeserializeAsync<LegacySystemData>(stream, StorageJsonOptions.CaseInsensitive, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            errors.Add($"Could not read {path}: {exception.Message}");
            return null;
        }
    }

    private static string GetFullPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.GetFullPath(path);
    }

    private static GalacticCoordinate? GetCoordinate(IReadOnlyList<double>? position)
    {
        return
            position is { Count: >= 3 }
            && double.IsFinite(position[0])
            && double.IsFinite(position[1])
            && double.IsFinite(position[2])
            ? new GalacticCoordinate(position[0], position[1], position[2])
            : null;
    }

    private sealed record LegacySystemData(
        string? Name,
        long Address,
        IReadOnlyList<double>? StarPos,
        DateTimeOffset? LastVisited,
        bool FssAllBodies
    );
}

public sealed record LegacySystemDataReadResult(
    IReadOnlyList<BoxelSystemObservation> Systems,
    IReadOnlyList<string> Errors
)
{
    public static LegacySystemDataReadResult Empty { get; } = new([], []);
}
