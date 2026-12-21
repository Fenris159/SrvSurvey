using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SrvSurvey.LocalizationTool;

if (args.Length >= 5 && string.Equals(args[0], "merge-source", StringComparison.Ordinal))
{
    await MergeSourcesAsync(args[1], args[2], args[3], args[4..]);
    return 0;
}

if (args.Length == 3 && string.Equals(args[0], "normalize-catalog", StringComparison.Ordinal))
{
    await NormalizeCatalogAsync(args[1], args[2]);
    return 0;
}

if (args.Length != 2)
{
    await Console.Error.WriteLineAsync(
        "Usage: SrvSurvey.LocalizationTool <repository-root> <output-json>\n"
            + "   or: SrvSurvey.LocalizationTool normalize-catalog <input-json> <output-json>"
    );
    return 2;
}

string repositoryRoot = Path.GetFullPath(args[0]);
string outputPath = Path.GetFullPath(args[1]);
var extractor = new LocalizationSourceExtractor(repositoryRoot);
IReadOnlyList<LocalizationSourceEntry> entries = extractor.Extract();
Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
await File.WriteAllTextAsync(
    outputPath,
    JsonSerializer.Serialize(entries, LocalizationJson.Indented).ReplaceLineEndings("\n") + "\n"
);
Console.WriteLine($"Extracted {entries.Count:N0} localizable strings to {outputPath}.");
return 0;

static async Task MergeSourcesAsync(
    string baselinePath,
    string freshPath,
    string outputPath,
    IReadOnlyList<string> refreshedFiles
)
{
    LocalizationSourceEntry[] baseline =
        JsonSerializer.Deserialize<LocalizationSourceEntry[]>(
            await File.ReadAllTextAsync(Path.GetFullPath(baselinePath)),
            LocalizationJson.Indented
        ) ?? [];
    LocalizationSourceEntry[] fresh =
        JsonSerializer.Deserialize<LocalizationSourceEntry[]>(
            await File.ReadAllTextAsync(Path.GetFullPath(freshPath)),
            LocalizationJson.Indented
        ) ?? [];
    var normalizedFiles = refreshedFiles
        .Select(path => path.Replace('\\', '/'))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    var affectedTexts = baseline
        .Concat(fresh)
        .Where(entry => normalizedFiles.Contains(entry.FirstSource))
        .Select(entry => entry.Text)
        .ToHashSet(StringComparer.Ordinal);
    Dictionary<string, LocalizationSourceEntry> freshByText = fresh.ToDictionary(
        entry => entry.Text,
        StringComparer.Ordinal
    );
    LocalizationSourceEntry[] merged = baseline
        .Where(entry => !affectedTexts.Contains(entry.Text))
        .Concat(affectedTexts.Where(freshByText.ContainsKey).Select(text => freshByText[text]))
        .OrderBy(entry => entry.Text, StringComparer.Ordinal)
        .ToArray();

    await File.WriteAllTextAsync(
        Path.GetFullPath(outputPath),
        JsonSerializer.Serialize(merged, LocalizationJson.Indented).ReplaceLineEndings("\n") + "\n",
        new UTF8Encoding(false)
    );
    Console.WriteLine(
        $"Merged {affectedTexts.Count:N0} targeted strings into " + $"{merged.Length:N0} localization sources."
    );
}

static async Task NormalizeCatalogAsync(string inputPath, string outputPath)
{
    await using FileStream stream = File.OpenRead(Path.GetFullPath(inputPath));
    using JsonDocument document = await JsonDocument.ParseAsync(stream);
    var result = new Dictionary<string, IReadOnlyList<LocalizationTranslationEntry>>(StringComparer.Ordinal);
    foreach (JsonProperty language in document.RootElement.EnumerateObject())
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        if (language.Value.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in language.Value.EnumerateObject())
            {
                entries[property.Name] = property.Value.GetString() ?? property.Name;
            }
        }
        else if (language.Value.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement element in language.Value.EnumerateArray())
            {
                string source = element.GetProperty("source").GetString() ?? string.Empty;
                entries[source] = element.GetProperty("translation").GetString() ?? source;
            }
        }

        result[language.Name] = entries
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => new LocalizationTranslationEntry(entry.Key, entry.Value))
            .ToArray();
    }

    await File.WriteAllTextAsync(
        Path.GetFullPath(outputPath),
        JsonSerializer.Serialize(result, LocalizationJson.Indented).ReplaceLineEndings("\n") + "\n",
        new UTF8Encoding(false)
    );
}

namespace SrvSurvey.LocalizationTool
{
    internal static class LocalizationJson
    {
        internal static JsonSerializerOptions Indented { get; } = new() { WriteIndented = true };
    }

    internal sealed class LocalizationSourceExtractor(string repositoryRoot)
    {
        private static readonly string[] CorePresentationSources =
        [
            "Routes/SpanshPlannerCatalog",
            "Routes/SpanshPlannerDefinition",
            "Routes/SpanshPlannerClient",
            "Routes/SpanshShipBuild",
            "Routes/FleetCarrierJumpCountdownTracker",
            "Search/BoxelPlanetClassifier",
            "Search/BoxelSearchState",
            "Search/BoxelSearchSession",
            "Search/BoxelCompletionAuditor",
            "Search/PlanetaryMiningPlan",
            "Routes/FleetCarrierFuelPlanner",
            "Routes/FollowRouteProgression",
        ];
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

        private static readonly HashSet<string> LocalizableAttributes = new(StringComparer.Ordinal)
        {
            "Text",
            "Content",
            "OnContent",
            "OffContent",
            "Header",
            "Title",
            "PlaceholderText",
            "ToolTip.Tip",
            "AutomationProperties.Name",
            "AutomationProperties.HelpText",
        };

        private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex HexColor = new(@"^#[0-9A-Fa-f]{3,8}$", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex FileOrUri = new(
            @"^(?:[A-Za-z][A-Za-z0-9+.-]*://.*|[A-Za-z]:\\.*|[/\\].*|\S*\.(?:json|png|jpe?g|gif|zip|tar|gz|dll|exe|cs|axaml|xaml|resx|xml|lua|csv|dat|lock|log|tmp|bak|db|toml|md|html?|svg)(?:[-.{].*)?)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            RegexTimeout
        );
        private static readonly Regex IsoDateTime = new(
            @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z$",
            RegexOptions.Compiled,
            RegexTimeout
        );
        private static readonly Regex NumericFormat = new(@"^[A-Za-z]\{\d+\}$", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex CodeFragment = new(
            "(?:=>|\\b(?:namespace|foreach)\\s|;\\s*\\}|\\{\\s*\\\")",
            RegexOptions.Compiled,
            RegexTimeout
        );

        public IReadOnlyList<LocalizationSourceEntry> Extract()
        {
            var entries = new Dictionary<string, LocalizationSourceEntry>(StringComparer.Ordinal);
            ExtractXaml(entries);
            ExtractCSharp(entries);
            ExtractRingMiningReference(entries);
            ExtractChatCommands(entries);
            return entries.Values.OrderBy(entry => entry.Text, StringComparer.Ordinal).ToArray();
        }

        private void ExtractChatCommands(IDictionary<string, LocalizationSourceEntry> entries)
        {
            string guide = Path.Combine(
                repositoryRoot,
                "src",
                "SrvSurvey.Desktop",
                "Resources",
                "chat-commands-guide.json"
            );
            using var document = JsonDocument.Parse(File.ReadAllText(guide));
            foreach (JsonElement section in document.RootElement.EnumerateArray())
            {
                foreach (JsonElement value in section.EnumerateObject().Select(field => field.Value))
                {
                    if (value.ValueKind == JsonValueKind.String)
                    {
                        Add(entries, value.GetString()!, guide, "guide");
                    }
                    else
                    {
                        foreach (JsonElement item in value.EnumerateArray())
                        {
                            Add(entries, item.GetString()!, guide, "guide");
                        }
                    }
                }
            }
        }

        private void ExtractXaml(IDictionary<string, LocalizationSourceEntry> entries)
        {
            string root = Path.Combine(repositoryRoot, "src", "SrvSurvey.Desktop");
            foreach (
                string? path in Directory
                    .EnumerateFiles(root, "*.axaml", SearchOption.AllDirectories)
                    .OrderBy(path => Path.GetRelativePath(root, path).Replace('\\', '/'), StringComparer.Ordinal)
            )
            {
                var document = XDocument.Load(path, LoadOptions.PreserveWhitespace);
                if (document.Descendants().Any(element => element.Name.LocalName == "DatePicker"))
                {
                    // Avalonia supplies these placeholders in the control template.
                    Add(entries, "day", path, "template");
                    Add(entries, "month", path, "template");
                    Add(entries, "year", path, "template");
                }

                foreach (XAttribute attribute in document.Descendants().Attributes())
                {
                    if (
                        !LocalizableAttributes.Contains(attribute.Name.LocalName)
                        || !TryNormalize(GetDisplayText(attribute.Value), out string? text)
                    )
                    {
                        continue;
                    }

                    Add(entries, text, path, "xaml");
                }
            }
        }

        private static string GetDisplayText(string value)
        {
            if (!value.StartsWith('{'))
            {
                return value;
            }

            int start = value.IndexOf("StringFormat=", StringComparison.Ordinal);
            if (start < 0)
            {
                return string.Empty;
            }

            string format = value[(start + "StringFormat=".Length)..^1].Split(',')[0].Trim('\'');
            if (format.StartsWith("{}", StringComparison.Ordinal))
            {
                format = format[2..];
            }
            return Regex.Replace(format, @"\{(\d+):[^}]+\}", "{$1}", RegexOptions.CultureInvariant, RegexTimeout);
        }

        /// <summary>Extracts canonical commodity and ring labels from their embedded reference data.</summary>
        private void ExtractRingMiningReference(IDictionary<string, LocalizationSourceEntry> entries)
        {
            string path = Path.Combine(
                repositoryRoot,
                "src",
                "SrvSurvey.Core",
                "Resources",
                "ReferenceData",
                "ring-mining-compositions.json"
            );
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            foreach (JsonElement ring in document.RootElement.GetProperty("Rings").EnumerateArray())
            {
                if (TryNormalize(ring.GetProperty("RingType").GetString() ?? string.Empty, out string? ringType))
                {
                    Add(entries, ringType, path, "reference");
                }
                foreach (
                    JsonElement item in ring.GetProperty("Laser")
                        .EnumerateArray()
                        .Concat(ring.GetProperty("Core").EnumerateArray())
                )
                {
                    if (TryNormalize(item.GetProperty("Name").GetString() ?? string.Empty, out string? name))
                    {
                        Add(entries, name, path, "reference");
                    }
                }
            }
        }

        /// <summary>Extracts desktop and shared Core presentation strings in a stable source-file order.</summary>
        private void ExtractCSharp(IDictionary<string, LocalizationSourceEntry> entries)
        {
            string root = Path.Combine(repositoryRoot, "src", "SrvSurvey.Desktop");
            foreach (
                string? path in Directory
                    .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                    .Concat(
                        CorePresentationSources
                            .Select(name => Path.Combine(repositoryRoot, "src", "SrvSurvey.Core", name + ".cs"))
                            .Where(File.Exists)
                    )
                    .Where(path => !IsBuildOutput(path))
                    .OrderBy(path => Path.GetRelativePath(root, path).Replace('\\', '/'), StringComparer.Ordinal)
            )
            {
                SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(File.ReadAllText(path));
                SyntaxNode syntaxRoot = syntaxTree.GetRoot();

                foreach (ExpressionSyntax expression in syntaxRoot.DescendantNodes().OfType<ExpressionSyntax>())
                {
                    if (
                        IsNestedStringExpression(expression)
                        || !TryCreateTemplate(expression, out string? template)
                        || !TryNormalize(template, out string? text)
                    )
                    {
                        continue;
                    }

                    Add(entries, text, path, "csharp");
                }
            }
        }

        private static bool IsBuildOutput(string path)
        {
            char separator = Path.DirectorySeparatorChar;
            return path.Contains($"{separator}bin{separator}", StringComparison.OrdinalIgnoreCase)
                || path.Contains($"{separator}obj{separator}", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsNestedStringExpression(ExpressionSyntax expression)
        {
            return expression.Parent is BinaryExpressionSyntax parent && parent.IsKind(SyntaxKind.AddExpression)
                || expression.Parent is InterpolationSyntax
                || expression.Ancestors().OfType<AttributeSyntax>().Any();
        }

        private static bool TryCreateTemplate(ExpressionSyntax expression, out string template)
        {
            int placeholderIndex = 0;
            bool containsText = false;
            template = BuildTemplate(expression, ref placeholderIndex, ref containsText);
            return containsText;
        }

        private static string BuildTemplate(
            ExpressionSyntax expression,
            ref int placeholderIndex,
            ref bool containsText
        )
        {
            switch (expression)
            {
                case LiteralExpressionSyntax literal
                    when literal.IsKind(SyntaxKind.StringLiteralExpression)
                        || literal.IsKind(SyntaxKind.Utf8StringLiteralExpression):
                    string literalValue = literal.Token.ValueText;
                    if (literalValue.Contains('\n'))
                    {
                        return string.Empty;
                    }

                    containsText = true;
                    return literalValue;

                case InterpolatedStringExpressionSyntax interpolated:
                    containsText = true;
                    var builder = new StringBuilder();
                    foreach (InterpolatedStringContentSyntax content in interpolated.Contents)
                    {
                        if (content is InterpolatedStringTextSyntax text)
                        {
                            builder.Append(text.TextToken.ValueText);
                        }
                        else if (content is InterpolationSyntax)
                        {
                            builder.Append('{').Append(placeholderIndex++).Append('}');
                        }
                    }

                    return builder.ToString();

                case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AddExpression):
                    return BuildTemplate(binary.Left, ref placeholderIndex, ref containsText)
                        + BuildTemplate(binary.Right, ref placeholderIndex, ref containsText);

                case ParenthesizedExpressionSyntax parenthesized:
                    return BuildTemplate(parenthesized.Expression, ref placeholderIndex, ref containsText);

                default:
                    return $"{{{placeholderIndex++}}}";
            }
        }

        private void Add(
            IDictionary<string, LocalizationSourceEntry> entries,
            string text,
            string path,
            string sourceKind
        )
        {
            if (entries.TryGetValue(text, out LocalizationSourceEntry? existing))
            {
                if (!existing.SourceKinds.Contains(sourceKind, StringComparer.Ordinal))
                {
                    entries[text] = existing with
                    {
                        SourceKinds = existing
                            .SourceKinds.Append(sourceKind)
                            .OrderBy(value => value, StringComparer.Ordinal)
                            .ToArray(),
                    };
                }

                return;
            }

            entries[text] = new LocalizationSourceEntry(
                text,
                text.Contains("{0}", StringComparison.Ordinal),
                [sourceKind],
                Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/')
            );
        }

        private static bool TryNormalize(string value, out string text)
        {
            text = Whitespace.Replace(value, " ").Trim();
            if (
                text.Length < 2
                || Regex.IsMatch(text, @"^M[0-9., -]+[a-zA-Z][0-9., -]", RegexOptions.CultureInvariant, RegexTimeout)
                || !text.Any(char.IsLetter)
                || HexColor.IsMatch(text)
                || FileOrUri.IsMatch(text)
                || IsoDateTime.IsMatch(text)
                || NumericFormat.IsMatch(text)
                || CodeFragment.IsMatch(text)
                || text.StartsWith("(?<", StringComparison.Ordinal)
                || text.StartsWith('^')
                || Regex.IsMatch(text, @"^\(\[[^\]]+\]\)", RegexOptions.CultureInvariant, RegexTimeout)
                || Regex.IsMatch(text, @"^[A-Za-z][A-Za-z0-9_-]*=", RegexOptions.CultureInvariant, RegexTimeout)
                || Regex.IsMatch(
                    text,
                    @"^[A-Za-z][A-Za-z0-9]*\{\d+\}(?:Brush|Property)$",
                    RegexOptions.CultureInvariant,
                    RegexTimeout
                )
                || string.Equals(text, "[Desktop Entry]", StringComparison.Ordinal)
                || text[0] is '$'
                || (text[0] == '#' && !text.Contains(' '))
                || text.StartsWith(':')
                || text.StartsWith('.')
                || text.StartsWith("--", StringComparison.Ordinal)
                || text.StartsWith('&')
                || text.StartsWith("*.", StringComparison.Ordinal)
                || text.StartsWith('"')
                || text.StartsWith(", \"", StringComparison.Ordinal)
                || Regex.IsMatch(text, @"^-[A-Za-z]", RegexOptions.CultureInvariant, RegexTimeout)
                || text.StartsWith("xmlns", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("x:", StringComparison.Ordinal)
                || (!text.Any(char.IsWhiteSpace) && text.Contains('_'))
                || text.Count(character => character is '{' or '}') % 2 != 0
            )
            {
                text = string.Empty;
                return false;
            }

            if (!text.Any(char.IsWhiteSpace) && text[0] is >= 'a' and <= 'z' && text.Any(char.IsUpper))
            {
                text = string.Empty;
                return false;
            }

            return true;
        }
    }

    internal sealed record LocalizationSourceEntry(
        string Text,
        bool IsFormat,
        IReadOnlyList<string> SourceKinds,
        string FirstSource
    );

    internal sealed record LocalizationTranslationEntry(string Source, string Translation);
}
