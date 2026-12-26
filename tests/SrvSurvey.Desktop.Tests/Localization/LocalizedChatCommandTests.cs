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
    private const string ShortGradeList = "l, m, h";

    private static readonly Regex Command = new(
        @"(?<![\w.*/])\.[a-z]+(?: (?:here|off|on|delete|move|rigs|splat|cancel|center|survey|complete|waypoint|next|prev"
            + @"|<[^>]+>(?:/<[^>]+>)?|\d+(?:\.\d+)?|(?:[lmh]|low|medium|high)/(?:[lmh]|low|medium|high)"
            + @"|ruby|haematite|jadeite|monazite|mon|ltd|A1|A 1|A01|Relic|Alpha)(?![\w/]))*"
            + @"|(?<![\w-])(?:--?|[=+])(?:<name>|helium|bacterium|bac|tus)(?!\w)",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );
    private static readonly Regex Grades = new(
        "l, m, or h|low, medium, or high",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(1)
    );

    /// <summary>Matches the list in any language, such as "l, m ou h", but not other letters.</summary>
    private static readonly Regex ShortGrades = new(
        @"(?<![A-Za-z])l[,、] ?m,? [^\s,]+ h(?![A-Za-z])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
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
            .Where(entry => Command.IsMatch(entry.Source) || Grades.IsMatch(entry.Source))
            .Where(entry => !entry.Source.Contains(".csv", StringComparison.Ordinal))
            .ToArray();

        Assert.True(commands.Length > 90);
        Assert.Contains(commands, entry => entry.Source.StartsWith("-<name> —", StringComparison.Ordinal));
        Assert.True(commands.Count(entry => Grades.IsMatch(entry.Source)) >= 6);
        Assert.True(commands.Count(entry => ShortGrades.IsMatch(entry.Source)) >= 5);
        Assert.Empty(
            commands.SelectMany(entry =>
                MissingWords(entry.Source, entry.Translation)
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

    /// <summary>One dash removes the nearest bookmark and two remove them all, so neither may stand for the other.</summary>
    [Theory]
    [InlineData("-<name> — Remove. Example: -helium.", "-<name> — Entfernen. Beispiel: --helium.", "-helium")]
    [InlineData("--<name> — Remove. Example: --helium.", "--<name> — Entfernen. Beispiel: -helium.", "--helium")]
    [InlineData("-<name> — Remove.", "--<name> — Entfernen.", "-<>")]
    [InlineData("-<name> — Remove.", "-<Name> — Entfernen.", null)]
    [InlineData("Each may be low, medium, or high.", "Jeweils low, mittel oder high.", "medium")]
    [InlineData("Use l, m, or h for low, medium, or high.", "Utilisez l, m ou h pour low, medium ou high.", null)]
    [InlineData("Use l, m, or h for low, medium, or high.", "使用 l、m 或 h 表示 low、medium 或 high。", null)]
    [InlineData("Use l, m, or h for low, medium, or high.", "Utilisez f, m ou e pour low, medium ou high.", "l, m, h")]
    public void ChangedCommandsAreReported(string source, string translation, string? missing)
    {
        string[] reported = MissingWords(source, translation).ToArray();

        Assert.Equal(missing is null ? [] : [missing], reported);
    }

    private static IEnumerable<string> MissingWords(string source, string translation) =>
        RequiredWords(source).Where(required => !Contains(Normalize(translation), required));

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
        if (Grades.IsMatch(source))
        {
            required = required.Concat(["low", "medium", "high"]);
        }
        if (ShortGrades.IsMatch(source))
        {
            required = required.Append(ShortGradeList);
        }
        return required.Distinct(StringComparer.Ordinal);
    }

    private static bool Contains(string translation, string required)
    {
        return Regex.IsMatch(
            translation,
            $"(?<!{(char.IsLetter(required[0]) ? "[A-Za-z]" : "[A-Za-z=+-]")}){Regex.Escape(required)}(?![A-Za-z])",
            RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1)
        );
    }

    /// <summary>
    /// Argument names such as &lt;bearing&gt; and the word before the last grade may be translated, and French puts
    /// special spaces around marks.
    /// </summary>
    private static string Normalize(string value)
    {
        string spaced = value.Replace('\u00a0', ' ').Replace('\u202f', ' ');
        return ShortGrades.Replace(Argument.Replace(spaced, "<>"), ShortGradeList);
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
