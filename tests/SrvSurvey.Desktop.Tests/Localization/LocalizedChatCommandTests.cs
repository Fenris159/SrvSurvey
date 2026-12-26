using System.Text.Json;
using System.Text.RegularExpressions;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.Tests.Localization;

/// <summary>
/// Chat commands are parsed in English, so every translation has to repeat the words a player types.
/// </summary>
public sealed class LocalizedChatCommandTests
{
    private const string PointTypes = "Point types for .add:";

    private static readonly Regex Command = new(
        @"(?<![\w.*/])\.[a-z]+(?: (?:here|off|on|delete|move|rigs|splat|cancel|center|survey|complete|waypoint|next|prev"
            + @"|<[^>]+>(?:/<[^>]+>)?|\d+(?:\.\d+)?|(?:[lmh]|low|medium|high)/(?:[lmh]|low|medium|high)"
            + @"|ruby|haematite|jadeite|monazite|mon|ltd|A1|A 1|A01|Relic|Alpha)(?![\w/]))*"
            + @"|(?<![\w-])(?:--?|[=+])(?:<name>|helium|bac|tus)\b",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );
    private static readonly Regex Argument = new("<[^<>]+>", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex Word = new("[A-Za-z]+", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static TheoryData<string> Languages => new("de", "es", "fr", "pt-BR", "ru", "zh-Hans");

    [Theory]
    [MemberData(nameof(Languages))]
    public void TranslationsKeepEveryWordThatAPlayerTypes(string language)
    {
        (string Source, string Translation)[] commands = ReadCatalog(language)
            .Where(entry => Command.IsMatch(entry.Source) && !entry.Source.Contains(".csv", StringComparison.Ordinal))
            .ToArray();

        Assert.True(commands.Length > 90);
        Assert.Empty(
            commands.SelectMany(entry =>
                RequiredWords(entry.Source)
                    .Where(required => !Contains(Normalize(entry.Translation), required))
                    .Select(required => $"{required} is missing from: {entry.Translation}")
            )
        );
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void CommandDescriptionsAreNotCutOff(string language)
    {
        Assert.DoesNotContain(
            ReadCatalog(language),
            entry => entry.Translation.TrimEnd().EndsWith('—') && entry.Source.Contains(" — ", StringComparison.Ordinal)
        );
    }

    private static IEnumerable<string> RequiredWords(string source)
    {
        IEnumerable<string> required = Command.Matches(source).Select(match => Normalize(match.Value));
        if (source.StartsWith(PointTypes, StringComparison.Ordinal))
        {
            required = required.Concat(
                Word.Matches(source[PointTypes.Length..])
                    .Select(match => match.Value)
                    .Where(word => word is "brokeObelisk" or "destructablePanel" || char.IsUpper(word[0]))
                    .Where(word => word is not "The")
            );
        }
        if (source.Contains("l, m, or h", StringComparison.Ordinal))
        {
            required = required.Concat(["low", "medium", "high"]);
        }
        return required.Distinct(StringComparer.Ordinal);
    }

    private static bool Contains(string translation, string required)
    {
        return Regex.IsMatch(
            translation,
            $"(?<![A-Za-z]){Regex.Escape(required)}(?![A-Za-z])",
            RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1)
        );
    }

    /// <summary>Argument names such as &lt;bearing&gt; may be translated, and French puts special spaces around marks.</summary>
    private static string Normalize(string value)
    {
        return Argument.Replace(value.Replace('\u00a0', ' ').Replace('\u202f', ' '), "<>");
    }

    private static (string Source, string Translation)[] ReadCatalog(string language)
    {
        using Stream stream = typeof(LocalizationCatalog).Assembly.GetManifestResourceStream(
            "SrvSurvey.Desktop.Resources.avalonia-localization.json"
        )!;
        using var document = JsonDocument.Parse(stream);
        return document
            .RootElement.GetProperty(language)
            .EnumerateArray()
            .Select(entry => (entry.GetProperty("source").GetString()!, entry.GetProperty("translation").GetString()!))
            .ToArray();
    }
}
