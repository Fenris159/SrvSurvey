using System.Globalization;
using System.Text.Json;

namespace SrvSurvey.Core.Journal;

/// <summary>A filename and header that agree on one part of a journal session.</summary>
public sealed record JournalFilePart(string Series, int Number, string? PreviousPath)
{
    public static JournalFilePart? Read(string path, JournalEventEnvelope? header)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string[] pieces = Path.GetFileName(path).Split('.');
        if (
            pieces.Length != 4
            || header?.EventName != "Fileheader"
            || !int.TryParse(pieces[2], NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            || number < 1
        )
        {
            return null;
        }
        if (
            (
                header.Payload.TryGetProperty("part", out JsonElement declared)
                || header.Payload.TryGetProperty("Part", out declared)
            ) && (declared.ValueKind != JsonValueKind.Number || !declared.TryGetInt32(out int part) || part != number)
        )
        {
            return null;
        }
        string previousFormat = pieces[2].StartsWith('0')
            ? "D" + pieces[2].Length.ToString(CultureInfo.InvariantCulture)
            : "D2";
        string? previous =
            number == 1
                ? null
                : Path.Combine(
                    Path.GetDirectoryName(Path.GetFullPath(path))!,
                    $"{pieces[0]}.{pieces[1]}.{(number - 1).ToString(previousFormat, CultureInfo.InvariantCulture)}.{pieces[3]}"
                );
        return new(pieces[1], number, previous);
    }

    /// <summary>Returns a normalized path identifying the multi-part journal series for a journal file.</summary>
    public static string? GetSeriesKey(string? journalPath)
    {
        if (string.IsNullOrWhiteSpace(journalPath))
        {
            return null;
        }

        string fullPath = Path.GetFullPath(journalPath);
        string[] filenameParts = Path.GetFileName(fullPath).Split('.');
        string seriesPath =
            filenameParts.Length < 4
            || !int.TryParse(filenameParts[^2], NumberStyles.None, CultureInfo.InvariantCulture, out _)
                ? fullPath
                : Path.Combine(
                    Path.GetDirectoryName(fullPath) ?? string.Empty,
                    string.Join('.', filenameParts[..^2]) + "." + filenameParts[^1]
                );
        return OperatingSystem.IsWindows() ? seriesPath.ToUpperInvariant() : seriesPath;
    }

    /// <summary>Returns the positive part number encoded in a multi-part journal filename, when present.</summary>
    public static int? GetPartNumber(string? journalPath)
    {
        if (string.IsNullOrWhiteSpace(journalPath))
        {
            return null;
        }

        string[] filenameParts = Path.GetFileName(journalPath).Split('.');
        return
            filenameParts.Length >= 4
            && int.TryParse(filenameParts[^2], NumberStyles.None, CultureInfo.InvariantCulture, out int part)
            && part >= 1
            ? part
            : null;
    }
}
