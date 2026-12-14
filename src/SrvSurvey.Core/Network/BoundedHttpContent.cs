using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SrvSurvey.Core.Network;

internal static class BoundedHttpContent
{
    private const int BufferSize = 64 * 1024;

    public static async Task<byte[]> ReadBytesAsync(
        HttpContent content,
        long maximumBytes,
        string description,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumBytes, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        if (content.Headers.ContentLength is > 0 && content.Headers.ContentLength > maximumBytes)
        {
            throw TooLarge(description, maximumBytes);
        }

        await using Stream input = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        int initialCapacity = content.Headers.ContentLength is > 0 and <= int.MaxValue
            ? (int)content.Headers.ContentLength.Value
            : 0;
        return await ReadStreamBytesAsync(input, maximumBytes, description, initialCapacity, cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task<byte[]> ReadStreamBytesAsync(
        Stream input,
        long maximumBytes,
        string description,
        int initialCapacity = 0,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumBytes, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        using MemoryStream output = initialCapacity > 0 ? new MemoryStream(initialCapacity) : new MemoryStream();
        byte[] buffer = new byte[BufferSize];
        while (true)
        {
            int read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return output.ToArray();
            }

            if (output.Length + read > maximumBytes)
            {
                throw TooLarge(description, maximumBytes);
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task<JsonDocument> ReadJsonDocumentAsync(
        HttpContent content,
        long maximumBytes,
        string description,
        CancellationToken cancellationToken = default
    )
    {
        byte[] bytes = await ReadBytesAsync(content, maximumBytes, description, cancellationToken)
            .ConfigureAwait(false);
        return JsonDocument.Parse(bytes);
    }

    public static async Task<JsonNode?> ReadJsonNodeAsync(
        HttpContent content,
        long maximumBytes,
        string description,
        CancellationToken cancellationToken = default
    )
    {
        byte[] bytes = await ReadBytesAsync(content, maximumBytes, description, cancellationToken)
            .ConfigureAwait(false);
        return JsonNode.Parse(bytes);
    }

    public static async Task<T?> ReadFromJsonAsync<T>(
        HttpContent content,
        long maximumBytes,
        string description,
        JsonSerializerOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        byte[] bytes = await ReadBytesAsync(content, maximumBytes, description, cancellationToken)
            .ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes, options ?? JsonSerializerOptions.Web);
    }

    public static async Task<string> ReadStringAsync(
        HttpContent content,
        long maximumBytes,
        string description,
        CancellationToken cancellationToken = default
    )
    {
        byte[] bytes = await ReadBytesAsync(content, maximumBytes, description, cancellationToken)
            .ConfigureAwait(false);
        Encoding encoding = ResolveEncoding(content.Headers.ContentType?.CharSet);
        return encoding.GetString(bytes);
    }

    public static Task<string> ReadStringPrefixAsync(
        HttpContent content,
        int maximumBytes,
        CancellationToken cancellationToken = default
    ) => ReadStringPrefixAsync(content, maximumBytes, appendEllipsis: true, cancellationToken);

    public static async Task<string> ReadStringPrefixAsync(
        HttpContent content,
        int maximumBytes,
        bool appendEllipsis,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumBytes, 1);

        await using Stream input = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream(maximumBytes);
        byte[] buffer = new byte[Math.Min(BufferSize, maximumBytes)];
        bool truncated = appendEllipsis && content.Headers.ContentLength > maximumBytes;
        while (output.Length < maximumBytes)
        {
            int remaining = maximumBytes - (int)output.Length;
            int read = await input
                .ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        if (appendEllipsis && !truncated && output.Length == maximumBytes)
        {
            truncated = await input.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) > 0;
        }

        Encoding encoding = ResolveEncoding(content.Headers.ContentType?.CharSet);
        return encoding.GetString(output.ToArray()) + (truncated ? "..." : string.Empty);
    }

    private static Encoding ResolveEncoding(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            return Encoding.UTF8;
        }

        try
        {
            return Encoding.GetEncoding(charset.Trim(' ', '\"'));
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }

    private static InvalidDataException TooLarge(string description, long maximumBytes)
    {
        return new InvalidDataException($"{description} exceeded the {maximumBytes:N0}-byte safety limit.");
    }
}
