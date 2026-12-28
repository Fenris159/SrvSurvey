using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SrvSurvey.Desktop.Localization;

public static class LocalizationCatalog
{
    private const string LegacyResourceName = "SrvSurvey.Desktop.Resources.baseline-localization.json";
    private const string ApplicationResourceName = "SrvSurvey.Desktop.Resources.avalonia-localization.json";
    private const int MaximumTranslatedLines = 40;

    /// <summary>The longest text of the app has about 1,500 characters.</summary>
    private const int MaximumTranslatedLength = 5_000;

    /// <summary>Each run of sentences is looked up, so a long text would take too long to draw.</summary>
    private const int MaximumTranslatedSentences = 10;
    private const string SourceResourceName = "SrvSurvey.Desktop.Resources.avalonia-localization-source.json";

    private static readonly HashSet<string> NamePlaceholders = new(StringComparer.Ordinal)
    {
        "Awaiting a visit",
        "Build preview",
        "Commander",
        "Exploration data sold",
        "Human settlement",
        "Last docked market",
        "Last docked shipyard",
        "New route",
        "Route complete",
        "Route paused",
        "Sold systems not identified in the journal",
        "Unavailable",
        "Unknown",
        "WAITING FOR SYSTEM",
    };

    /// <summary>The English plural endings in texts such as "3 saved routes", which other languages do not use.</summary>
    private static readonly HashSet<string> EnglishPluralEndings = new(StringComparer.Ordinal)
    {
        "s",
        "es",
        "y",
        "ies",
    };

    /// <summary>Chinese labels put the shortcut key after the text, as in "关闭(&amp;Q)".</summary>
    private static readonly Regex AcceleratorSuffix = new(
        @"^(.*)\(&\w\)(.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    private static readonly Regex NamePlaceholderPhrase = new(
        "^(?:(?:All|Choose|Current|No|None -|Not|Select|Unknown|Unnamed|Waiting) |.* not reported$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    /// <summary>The space between two sentences. The text parts and the spaces are both kept when it splits a text.</summary>
    private static readonly Regex SentenceBreak = new(
        @"(?<=[.!?…])(\s+)(?=[\p{Lu}\d])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    /// <summary>A blank such as "{0}" in a text of the app.</summary>
    private static readonly Regex Placeholder = new(
        @"\{(\d+)\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    /// <summary>The finished texts, which are compared by reference and are forgotten when nothing shows them.</summary>
    private static readonly ConditionalWeakTable<string, string> TranslatedTexts = [];

    private static readonly IReadOnlyDictionary<string, string> EmptyTranslations = new Dictionary<string, string>();
    private static readonly IReadOnlyDictionary<string, TranslationCandidate> EmptyNormalizedTranslations =
        new Dictionary<string, TranslationCandidate>();
    private static readonly ConcurrentDictionary<string, LoadedLanguage> LoadedLanguages = new(StringComparer.Ordinal);
    private static readonly Lazy<int> LazySourceCount = new(LoadSourceCount);
    private static IReadOnlyDictionary<string, string> translations = EmptyTranslations;
    private static IReadOnlyDictionary<string, string> applicationTranslations = EmptyTranslations;
    private static IReadOnlyDictionary<string, TranslationCandidate> normalizedTranslations =
        EmptyNormalizedTranslations;
    private static IReadOnlyList<FormatTranslationPattern> formatPatterns = [];

    public static IReadOnlyList<LocalizationLanguage> Languages { get; } =
    [
        new("en", "English"),
        new("de", "Deutsch"),
        new("es", "Español"),
        new("fr", "Français"),
        new("pt-BR", "Português (Brasil)"),
        new("ru", "Русский"),
        new("zh-Hans", "简体中文"),
        new("ps", "Pseudo"),
    ];

    public static string CurrentLanguage { get; private set; } = "en";

    internal static bool IsTranslationActive => !string.Equals(CurrentLanguage, "en", StringComparison.Ordinal);

    internal static int LegacyTranslationCount => translations.Count;

    internal static int ApplicationTranslationCount => applicationTranslations.Count;

    internal static int SourceCount => LazySourceCount.Value;

    public static void Initialize(string? language)
    {
        string normalized = NormalizeLanguage(language);
        CurrentLanguage = normalized;
        if (normalized == "en")
        {
            translations = EmptyTranslations;
            applicationTranslations = EmptyTranslations;
            normalizedTranslations = EmptyNormalizedTranslations;
            formatPatterns = [];
            return;
        }

        LoadedLanguage loaded = LoadedLanguages.GetOrAdd(normalized, LoadLanguage);
        translations = loaded.LegacyTranslations;
        applicationTranslations = loaded.ApplicationTranslations;
        normalizedTranslations = loaded.NormalizedTranslations;
        formatPatterns = loaded.FormatPatterns;
    }

    private static LoadedLanguage LoadLanguage(string normalized)
    {
        IReadOnlyDictionary<string, string> loadedLegacy = LoadLegacyTranslations(normalized);
        IReadOnlyDictionary<string, string> loadedApplication = LoadApplicationTranslations(normalized);
        IReadOnlyDictionary<string, TranslationCandidate> loadedNormalized = loadedLegacy
            .Select(entry => new TranslationCandidate(entry.Key, entry.Value))
            .GroupBy(candidate => NormalizeSource(candidate.Source), StringComparer.Ordinal)
            .Where(group => group.Key.Length > 1 && group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        FormatTranslationPattern[] loadedPatterns = loadedApplication
            .Where(entry => FormatTranslationPattern.IsTemplate(entry.Key))
            .Where(entry => !LocalizationBlanks.IsTranslatedWhereBuilt(entry.Key))
            .Select(entry => FormatTranslationPattern.Create(entry.Key, entry.Value))
            .OrderByDescending(pattern => pattern.StartsWithWord)
            .ThenByDescending(pattern => pattern.Anchor.Length)
            .ThenByDescending(pattern => pattern.Source.Length)
            .ToArray();
        return new LoadedLanguage(loadedLegacy, loadedApplication, loadedNormalized, loadedPatterns);
    }

    private sealed record LoadedLanguage(
        IReadOnlyDictionary<string, string> LegacyTranslations,
        IReadOnlyDictionary<string, string> ApplicationTranslations,
        IReadOnlyDictionary<string, TranslationCandidate> NormalizedTranslations,
        IReadOnlyList<FormatTranslationPattern> FormatPatterns
    );

    /// <summary>
    /// Finds the entry for a whole phrase, but not for format patterns. The app's own entry comes first because it was
    /// translated for this exact text. The older catalog also allows for case and punctuation.
    /// </summary>
    internal static string? FindExactTranslation(string source)
    {
        if (
            applicationTranslations.TryGetValue(source, out string? exact)
            || translations.TryGetValue(source, out exact)
        )
        {
            return exact;
        }

        return normalizedTranslations.TryGetValue(NormalizeSource(source), out TranslationCandidate? candidate)
            ? AdaptPresentation(source, candidate)
            : null;
    }

    /// <summary>
    /// Translates text shown in place of a missing name, such as "Unknown system", and returns every other value
    /// unchanged so that a real name is never mistaken for a catalog entry.
    /// </summary>
    internal static string TranslateNamePlaceholder(string? source)
    {
        if (string.IsNullOrEmpty(source))
        {
            return source ?? string.Empty;
        }

        return IsNamePlaceholder(source) ? FindExactTranslation(source) ?? source : source;
    }

    /// <summary>
    /// Translates one of the app's own labels before it goes into a longer text, and keeps the spaces around it. A
    /// sentence is translated without changing what was inserted, because that is usually a name or a note.
    /// </summary>
    internal static string TranslateLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label) || !IsTranslationActive)
        {
            return label ?? string.Empty;
        }

        string text = label.Trim();
        return label.Replace(text, Translate(text), StringComparison.Ordinal);
    }

    /// <summary>
    /// Translates a text of the app and then puts the values in its blanks. This is for short texts such as "{0} star",
    /// which are not recognized in a displayed text, because "Death star" could also be the name of a ship.
    /// </summary>
    internal static string TranslateTemplate(string template, params IReadOnlyList<string> values)
    {
        string? translation = FindExactTranslation(template);
        string text = Placeholder.Replace(
            translation ?? template,
            blank => values[int.Parse(blank.Groups[1].ValueSpan, CultureInfo.InvariantCulture)]
        );
        return translation is null ? text : MarkAsTranslated(text);
    }

    /// <summary>
    /// Remembers a finished text, so that it is not translated again when a control shows it. In another language a
    /// name can come first, and "Map the stars gespeichert." would then be read as a text about a map.
    /// </summary>
    private static string MarkAsTranslated(string text)
    {
        TranslatedTexts.TryAdd(text, text);
        return text;
    }

    /// <summary>Puts sentences of the app one after the other and translates each on its own.</summary>
    internal static string JoinSentences(params IEnumerable<string?> sentences) =>
        string.Join(
            ' ',
            sentences
                .Where(sentence => !string.IsNullOrWhiteSpace(sentence))
                .Select(sentence => TranslateLabel(sentence).Trim())
        );

    private static bool IsNamePlaceholder(string source) =>
        NamePlaceholders.Contains(source) || NamePlaceholderPhrase.IsMatch(source);

    public static string Translate(string? source)
    {
        if (string.IsNullOrEmpty(source))
        {
            return source ?? string.Empty;
        }

        if (TranslatedTexts.TryGetValue(source, out _))
        {
            return source;
        }

        if (FindExactTranslation(source) is { } exact)
        {
            return exact;
        }

        string? translation = IsTooLong(source)
            ? null
            : TranslateLines(source) ?? FindFormatTranslation(source, isInserted: false);
        return translation is null ? source : MarkAsTranslated(translation);
    }

    /// <summary>
    /// Checks for a text that is much longer than any text of the app, such as a log. It is shown as it is, because a
    /// search for app texts in it would take too long.
    /// </summary>
    private static bool IsTooLong(string source) =>
        source.Length > MaximumTranslatedLength
        || source.Count(character => character == '\n') >= MaximumTranslatedLines;

    /// <summary>
    /// Translates each line on its own, as in "Estimated reward:" above an amount. Returns nothing if no line has a
    /// translation, because an error message with several lines can still be part of one sentence. Someone's words
    /// with several lines stay together as they are.
    /// </summary>
    private static string? TranslateLines(string source)
    {
        string[] lines = source.Split('\n');
        if (!IsTranslationActive || lines.Length < 2)
        {
            return null;
        }

        foreach (FormatTranslationPattern pattern in formatPatterns.Where(pattern => pattern.CanHoldSomeonesWords))
        {
            if (pattern.TryTranslate(source, out string note, out _))
            {
                return note;
            }
        }

        string translated = string.Join('\n', lines.Select(TranslatePart));
        return string.Equals(translated, source, StringComparison.Ordinal) ? null : translated;
    }

    /// <summary>
    /// Translates a line or an inserted value if it is certainly a text of the app, and keeps the spaces around it.
    /// </summary>
    private static string TranslatePart(string part)
    {
        string text = part.Trim();
        return (FindExactPartTranslation(text) ?? FindFormatTranslation(text, isInserted: true)) is { } translation
            ? part.Replace(text, translation, StringComparison.Ordinal)
            : part;
    }

    /// <summary>Finds the entry for a part of a text. A single word is left out, because it can also be a name.</summary>
    private static string? FindExactPartTranslation(string part) =>
        part.Contains(' ', StringComparison.Ordinal) || part.EndsWith(':') || EndsSentence(part)
            ? FindExactTranslation(part)
            : null;

    private static bool EndsSentence(string text) => text.Length > 0 && text[^1] is '.' or '!' or '?' or '…';

    /// <summary>
    /// Finds the pattern for a text with inserted values. An inserted sentence can also be a note, so it is only
    /// compared with patterns that have enough words of the app.
    /// </summary>
    private static string? FindFormatTranslation(string source, bool isInserted)
    {
        foreach (FormatTranslationPattern pattern in formatPatterns)
        {
            if (
                (isInserted && !pattern.IsSpecific)
                || !pattern.TryTranslate(source, out string formatted, out bool hasSentenceBreakInBlank)
            )
            {
                continue;
            }

            if (!hasSentenceBreakInBlank || pattern.CanHoldSomeonesWords)
            {
                return formatted;
            }

            // A few common words around several sentences, such as "{0} at {1}", are no text of the app.
            if (pattern.IsSpecific)
            {
                return TranslateSentences(source, requireAll: true) ?? formatted;
            }
        }

        return TranslateSentences(source, requireAll: false);
    }

    /// <summary>
    /// Translates sentences that were put one after the other, as in a result with a warning after it. Returns nothing
    /// if no sentence has a translation, or with <paramref name="requireAll"/> if one of them has none.
    /// </summary>
    private static string? TranslateSentences(string source, bool requireAll)
    {
        // The split keeps the spaces, so every second piece is a sentence.
        string[] pieces = SentenceBreak.Split(source);
        if (pieces.Length is 1 or > (2 * MaximumTranslatedSentences) - 1)
        {
            return null;
        }

        var result = new StringBuilder();
        bool isTranslated = false;
        int start = 0;
        while (start < pieces.Length)
        {
            (string? translation, int end) = TranslateLongestRun(pieces, start);
            if (translation is null && requireAll && pieces[start].Any(char.IsLetter))
            {
                return null;
            }

            isTranslated |= translation is not null;
            result.Append(translation ?? pieces[start]);
            if (end < pieces.Length)
            {
                result.Append(pieces[end]);
            }

            start = end + 1;
        }

        return isTranslated ? result.ToString() : null;
    }

    /// <summary>
    /// Translates as many sentences as possible with one entry, but not the whole text, because it has no entry.
    /// </summary>
    private static (string? Translation, int End) TranslateLongestRun(string[] pieces, int start)
    {
        int longest = start == 0 ? pieces.Length - 2 : pieces.Length;
        for (int end = longest; end > start; end -= 2)
        {
            string run = string.Concat(pieces[start..end]);
            string? translation =
                FindExactPartTranslation(run)
                ?? formatPatterns
                    .Where(pattern => pattern.IsSpecific)
                    .Select(pattern =>
                        pattern.TryTranslate(run, out string formatted, out bool hasSentenceBreakInBlank)
                        && !hasSentenceBreakInBlank
                            ? formatted
                            : null
                    )
                    .FirstOrDefault(formatted => formatted is not null);
            if (translation is not null)
            {
                return (translation, end);
            }
        }

        return (null, start + 1);
    }

    public static string NormalizeLanguage(string? language)
    {
        string? value = language?.Trim();
        return Languages
                .FirstOrDefault(option => string.Equals(option.Code, value, StringComparison.OrdinalIgnoreCase))
                ?.Code
            ?? "en";
    }

    public static void ApplyCulture(string? language)
    {
        string normalized = NormalizeLanguage(language);
        var culture = CultureInfo.CreateSpecificCulture(normalized);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    private static string NormalizeSource(string source)
    {
        string value = source
            .Replace("&", string.Empty, StringComparison.Ordinal)
            .Replace("…", "...", StringComparison.Ordinal)
            .Trim();
        if (value.EndsWith("...", StringComparison.Ordinal))
        {
            value = value[..^3].TrimEnd();
        }

        if (value.EndsWith(':'))
        {
            value = value[..^1].TrimEnd();
        }

        return string.Join(
                ' ',
                value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            )
            .ToUpperInvariant();
    }

    private static string AdaptPresentation(string source, TranslationCandidate candidate)
    {
        string translated = source.Contains('&', StringComparison.Ordinal)
            ? candidate.Translation
            : AcceleratorSuffix
                .Replace(candidate.Translation, "$1$2")
                .Replace("&", string.Empty, StringComparison.Ordinal);
        translated = AlignTrailingMark(source, candidate.Source, translated, ':');
        translated = AlignEllipsis(source, candidate.Source, translated);
        return IsAllUpper(source) ? translated.ToUpper(CultureInfo.CurrentUICulture) : translated;
    }

    private static string AlignTrailingMark(string source, string candidateSource, string translated, char mark)
    {
        bool sourceHasMark = source.TrimEnd().EndsWith(mark);
        bool candidateHasMark = candidateSource.TrimEnd().EndsWith(mark);
        if (sourceHasMark == candidateHasMark)
        {
            return translated;
        }

        return sourceHasMark ? translated.TrimEnd() + mark : translated.TrimEnd().TrimEnd(mark);
    }

    private static string AlignEllipsis(string source, string candidateSource, string translated)
    {
        bool sourceHasEllipsis = HasEllipsis(source);
        bool candidateHasEllipsis = HasEllipsis(candidateSource);
        if (sourceHasEllipsis == candidateHasEllipsis)
        {
            return translated;
        }

        if (sourceHasEllipsis)
        {
            return translated.TrimEnd() + (source.TrimEnd().EndsWith('…') ? "…" : "...");
        }

        string value = translated.TrimEnd();
        return value.EndsWith('…')
            ? value[..^1].TrimEnd()
            : (value.EndsWith("...", StringComparison.Ordinal)) switch
            {
                true => value[..^3].TrimEnd(),
                false => value,
            };
    }

    private static bool HasEllipsis(string value)
    {
        string trimmed = value.TrimEnd();
        return trimmed.EndsWith('…') || trimmed.EndsWith("...", StringComparison.Ordinal);
    }

    private static bool IsAllUpper(string value)
    {
        char[] letters = value.Where(char.IsLetter).ToArray();
        return letters.Length > 0 && letters.All(char.IsUpper);
    }

    private sealed record TranslationCandidate(string Source, string Translation);

    private static IReadOnlyDictionary<string, string> LoadLegacyTranslations(string language)
    {
        using JsonDocument document = OpenResource(LegacyResourceName);
        if (
            !document.RootElement.TryGetProperty(language, out JsonElement languageMap)
            || languageMap.ValueKind != JsonValueKind.Object
        )
        {
            return EmptyTranslations;
        }

        return languageMap
            .EnumerateObject()
            .ToDictionary(
                property => property.Name,
                property => property.Value.GetString() ?? property.Name,
                StringComparer.Ordinal
            );
    }

    private static IReadOnlyDictionary<string, string> LoadApplicationTranslations(string language)
    {
        using JsonDocument document = OpenResource(ApplicationResourceName);
        if (
            !document.RootElement.TryGetProperty(language, out JsonElement languageMap)
            || languageMap.ValueKind != JsonValueKind.Array
        )
        {
            return EmptyTranslations;
        }

        return languageMap
            .EnumerateArray()
            .ToDictionary(
                element => element.GetProperty("source").GetString() ?? string.Empty,
                element =>
                    element.GetProperty("translation").GetString()
                    ?? element.GetProperty("source").GetString()
                    ?? string.Empty,
                StringComparer.Ordinal
            );
    }

    private static int LoadSourceCount()
    {
        using JsonDocument document = OpenResource(SourceResourceName);
        return document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement.GetArrayLength() : 0;
    }

    private static JsonDocument OpenResource(string resourceName)
    {
        Stream stream =
            typeof(LocalizationCatalog).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The embedded localization catalog {resourceName} is missing.");
        try
        {
            return JsonDocument.Parse(stream);
        }
        finally
        {
            stream.Dispose();
        }
    }

    private sealed class FormatTranslationPattern
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

        /// <summary>A placeholder that completes a whole word, unlike the one in a size such as "{0}x{1}".</summary>
        private static readonly Regex PluralPlaceholder = new(
            @"(?<=[a-z]{3})\{(\d+)\}",
            RegexOptions.Compiled | RegexOptions.CultureInvariant,
            RegexTimeout
        );

        private static readonly Regex LeadingWord = new(
            "^[^{]*[A-Za-z]{3}",
            RegexOptions.Compiled | RegexOptions.CultureInvariant,
            RegexTimeout
        );

        /// <summary>A blank before ordinary words, as in "{0} ships" or "{0} of {1}".</summary>
        private static readonly Regex BlankBeforeWord = new(
            @"^\{\d+\} (?:[a-z]|\{)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant,
            RegexTimeout
        );

        private const int MinimumSpecificAnchorLength = 12;

        private readonly Regex matcher;
        private readonly string translation;
        private readonly HashSet<string> pluralEndings;
        private readonly HashSet<string> labelBlanks;
        private readonly HashSet<string> messageBlanks;
        private readonly IReadOnlyList<string> literals;
        private readonly bool couldBeName;

        private FormatTranslationPattern(
            string source,
            string translation,
            Regex matcher,
            IReadOnlyList<string> literals
        )
        {
            Source = source;
            this.translation = translation;
            this.matcher = matcher;
            this.literals = literals;
            Anchor = literals.MaxBy(value => value.Length) ?? string.Empty;
            StartsWithWord = LeadingWord.IsMatch(source);
            pluralEndings = PluralPlaceholder
                .Matches(source)
                .Select(match => match.Groups[1].Value)
                .ToHashSet(StringComparer.Ordinal);
            couldBeName = !IsSpecific && BlankBeforeWord.IsMatch(source);
            CanHoldSomeonesWords = LocalizationBlanks.CanHoldSomeonesWords(source);
            labelBlanks = ToBlankNames(LocalizationBlanks.LabelsIn(source));
            messageBlanks = ToBlankNames(LocalizationBlanks.MessagesIn(source));
        }

        private static HashSet<string> ToBlankNames(IEnumerable<int> numbers) =>
            numbers.Select(number => number.ToString(CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);

        public string Source { get; }

        public string Anchor { get; }

        /// <summary>
        /// Gets whether the text begins with words of the app. Such a text is tried first, because a note or a name
        /// at its end can contain the words of a text that begins with a blank.
        /// </summary>
        public bool StartsWithWord { get; }

        /// <summary>
        /// Gets whether the text has enough words of the app to recognize it in a text that someone could have written.
        /// </summary>
        public bool IsSpecific => StartsWithWord || HasManyWords;

        /// <summary>Gets whether the text has a long run of words of the app, which nobody would use as a name.</summary>
        public bool HasManyWords => Anchor.Length >= MinimumSpecificAnchorLength;

        /// <summary>Gets whether a blank can hold a note, which stays as it is.</summary>
        public bool CanHoldSomeonesWords { get; }

        public static bool IsTemplate(string source)
        {
            return Placeholder.IsMatch(source);
        }

        public static FormatTranslationPattern Create(string source, string translation)
        {
            var expression = new StringBuilder("^");
            var literals = new List<string>();
            int offset = 0;
            foreach (Match placeholder in Placeholder.Matches(source))
            {
                string literal = source[offset..placeholder.Index];
                literals.Add(literal);
                expression.Append(Regex.Escape(literal));
                expression.Append("(?<arg").Append(placeholder.Groups[1].Value).Append(">.*?)");
                offset = placeholder.Index + placeholder.Length;
            }

            string tail = source[offset..];
            literals.Add(tail);
            expression.Append(Regex.Escape(tail)).Append('$');
            return new FormatTranslationPattern(
                source,
                translation,
                new Regex(
                    expression.ToString(),
                    RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline,
                    RegexTimeout
                ),
                literals
            );
        }

        /// <summary>
        /// Checks that all words of the app are in the text and in the right order. The expression then finds them
        /// without trying many combinations, so a long text cannot hold up the interface.
        /// </summary>
        private bool HasAllWords(string source)
        {
            string last = literals[^1];
            if (
                !source.StartsWith(literals[0], StringComparison.Ordinal)
                || !source.EndsWith(last, StringComparison.Ordinal)
            )
            {
                return false;
            }

            int position = literals[0].Length;
            int end = source.Length - last.Length;
            foreach (string words in literals.Skip(1).SkipLast(1))
            {
                int found =
                    position > end ? -1 : source.IndexOf(words, position, end - position, StringComparison.Ordinal);
                if (found < 0)
                {
                    return false;
                }

                position = found + words.Length;
            }

            return position <= end;
        }

        /// <summary>
        /// Translates a text of the app with values in its blanks. For an inserted text, only the labels in its blanks
        /// are translated.
        /// </summary>
        public bool TryTranslate(
            string source,
            out string result,
            out bool hasSentenceBreakInBlank,
            bool isInserted = false
        )
        {
            hasSentenceBreakInBlank = false;
            if (!HasAllWords(source))
            {
                result = string.Empty;
                return false;
            }

            Match match = matcher.Match(source);
            if (!match.Success || (couldBeName && !StartsWithNumberOrLabel(match)))
            {
                result = string.Empty;
                return false;
            }

            hasSentenceBreakInBlank = match
                .Groups.Values.Skip(1)
                .Any(blank =>
                    blank.Value.Contains('\n', StringComparison.Ordinal) || SentenceBreak.IsMatch(blank.Value)
                );
            result = Placeholder.Replace(
                translation,
                placeholder => FormatArgument(match, placeholder.Groups[1].Value, isInserted)
            );
            return true;
        }

        /// <summary>
        /// Checks a short text that begins with a blank. "3 ships" and "Theme opacity" are texts of the app, but
        /// "Ghost ships" and "Pride of Sol" are names that a player gave to a ship or a carrier.
        /// </summary>
        private bool StartsWithNumberOrLabel(Match match)
        {
            Group first = match.Groups[1];
            string value = first.Value.TrimStart('+', '-', '−', '~', '≈', '<', '>');
            return (value.Length > 0 && char.IsDigit(value[0]))
                || (
                    labelBlanks.Any(number => first.Name == $"arg{number}")
                    && FindExactTranslation(first.Value) is not null
                );
        }

        /// <summary>
        /// Translates a sentence that the app put into another text, such as the reason for a failure. The sentence must
        /// have many words of the app, because "Map the stars!" can also be a name.
        /// </summary>
        private static string TranslateMessage(string value)
        {
            string text = value.Trim();
            return
                EndsSentence(text)
                && (char.IsUpper(text[0]) || char.IsDigit(text[0]))
                && text.Count(char.IsWhiteSpace) >= 2
                ? TranslateInsertedText(value, pattern => pattern.HasManyWords)
                : value;
        }

        /// <summary>Translates a label, or a list of labels such as "Raw, Encoded".</summary>
        private static string TranslateInsertedLabel(string value)
        {
            string translated = TranslateInsertedText(value, pattern => pattern.IsSpecific);
            return string.Equals(translated, value, StringComparison.Ordinal) ? TranslateLabels(value) : translated;
        }

        private static string TranslateLabels(string value) =>
            string.Join(", ", value.Split(", ").Select(item => FindExactTranslation(item) ?? item));

        /// <summary>
        /// Translates a text of the app inside another text. It does not search for texts inside the inserted one, so a
        /// long value cannot nest without end.
        /// </summary>
        private static string TranslateInsertedText(string value, Func<FormatTranslationPattern, bool> canUse)
        {
            string text = value.Trim();
            string? translation =
                FindExactPartTranslation(text)
                ?? formatPatterns
                    .Where(canUse)
                    .Select(pattern =>
                        pattern.TryTranslate(
                            text,
                            out string inserted,
                            out bool hasSentenceBreakInBlank,
                            isInserted: true
                        ) && !hasSentenceBreakInBlank
                            ? inserted
                            : null
                    )
                    .FirstOrDefault(inserted => inserted is not null);
            return translation is null ? value : value.Replace(text, translation, StringComparison.Ordinal);
        }

        /// <summary>
        /// Returns what the app inserted as it is, because that is usually a name or a note. An English plural ending
        /// is left out. A blank that always holds a label is translated, and so is a message of the app.
        /// </summary>
        private string FormatArgument(Match match, string number, bool isInserted)
        {
            string value = match.Groups[$"arg{number}"].Value;
            if (labelBlanks.Contains(number))
            {
                return isInserted ? TranslateLabels(value) : TranslateInsertedLabel(value);
            }

            if (pluralEndings.Contains(number) && EnglishPluralEndings.Contains(value))
            {
                return string.Empty;
            }

            return !isInserted && messageBlanks.Contains(number) ? TranslateMessage(value) : value;
        }
    }
}

public sealed record LocalizationLanguage(string Code, string DisplayName);
