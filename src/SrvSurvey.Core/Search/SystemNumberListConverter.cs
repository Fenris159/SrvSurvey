using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SrvSurvey.Core.Search;

/// <summary>
/// Stores ascending system numbers as ranges, such as "0-41,43". An audited
/// sector can hold thousands of boxels, and every change saves all of them.
/// Early test builds stored a plain array, which is still read.
/// </summary>
internal sealed class SystemNumberListConverter : JsonConverter<IReadOnlyList<int>>
{
    /// <summary>More numbers than any boxel holds, so a longer list or a higher number is damaged.</summary>
    internal const int MaximumCount = 1_000_000;

    public override IReadOnlyList<int> Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    )
    {
        List<int> numbers = reader.TokenType switch
        {
            JsonTokenType.String => ReadRanges(reader.GetString()!),
            JsonTokenType.StartArray => ReadArray(ref reader),
            _ => throw new JsonException("System numbers must be stored as text."),
        };
        return numbers.Distinct().Order().ToArray();
    }

    private static List<int> ReadRanges(string text)
    {
        var numbers = new List<int>();
        foreach (string range in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] bounds = range.Split('-', 2);
            int start = ParseNumber(bounds[0]);
            int end = ParseNumber(bounds[^1]);
            if (end < start || end - start >= MaximumCount - numbers.Count)
            {
                throw new JsonException($"The system number range is invalid: {range}");
            }
            numbers.AddRange(Enumerable.Range(start, end - start + 1));
        }
        return numbers;
    }

    private static List<int> ReadArray(ref Utf8JsonReader reader)
    {
        var numbers = new List<int>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (
                numbers.Count >= MaximumCount
                || reader.TokenType != JsonTokenType.Number
                || !reader.TryGetInt32(out int number)
                || number is < 0 or >= MaximumCount
            )
            {
                throw new JsonException("The system number list holds an invalid number.");
            }
            numbers.Add(number);
        }
        return numbers;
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
        return
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number < MaximumCount
            ? number
            : throw new JsonException($"The system number is invalid: {text}");
    }
}
