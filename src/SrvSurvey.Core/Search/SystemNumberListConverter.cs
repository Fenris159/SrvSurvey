using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SrvSurvey.Core.Search;

/// <summary>
/// Stores ascending system numbers as ranges, such as "0-41,43". An audited
/// sector can hold thousands of boxels, and every change saves all of them.
/// </summary>
internal sealed class SystemNumberListConverter : JsonConverter<IReadOnlyList<int>>
{
    private const int MaximumRangeLength = 1_000_000;

    public override IReadOnlyList<int> Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    )
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("System numbers must be stored as text.");
        }

        var numbers = new SortedSet<int>();
        foreach (string range in reader.GetString()!.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] bounds = range.Split('-', 2);
            int start = ParseNumber(bounds[0]);
            int end = ParseNumber(bounds[^1]);
            if (end < start || end - start >= MaximumRangeLength)
            {
                throw new JsonException($"The system number range is invalid: {range}");
            }
            numbers.UnionWith(Enumerable.Range(start, end - start + 1));
        }
        return [.. numbers];
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<int> value, JsonSerializerOptions options)
    {
        var text = new StringBuilder();
        int start = 0;
        for (int index = 0; index < value.Count; index++)
        {
            if (index + 1 < value.Count && value[index + 1] == value[index] + 1)
            {
                continue;
            }

            text.Append(text.Length == 0 ? "" : ",").Append(CultureInfo.InvariantCulture, $"{value[start]}");
            if (index > start)
            {
                text.Append(CultureInfo.InvariantCulture, $"-{value[index]}");
            }
            start = index + 1;
        }
        writer.WriteStringValue(text.ToString());
    }

    private static int ParseNumber(string text)
    {
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            ? number
            : throw new JsonException($"The system number is invalid: {text}");
    }
}
