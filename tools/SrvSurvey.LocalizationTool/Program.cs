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

        /// <summary>Core files whose sentences go to a report, a shared message, a log or an exception instead of the interface.</summary>
        private static readonly string[] CoreFilesWithoutInterfaceText =
        [
            "Discord/DiscordCarrierMessageFormatter",
            "Colonization/ColonizationProjectCsvExporter",
            "Colonization/RavenColonialClient",
            "Diagnostics/ProviderFailureLog",
            "Frontier/FrontierCapiSnapshotParser",
            "Journeys/JourneyReport",
            "Mining/MineMapCsvExporter",
            "Mining/MiningReport",
            "Network/EddnMessageSanitizer",
        ];

        /// <summary>
        /// Labels from Core that the interface shows. Sentences are found automatically, but a short label looks the
        /// same as a key or a file name, so it is listed here.
        /// </summary>
        private static readonly string[] CoreLabels =
        [
            "Abandoned",
            "Activating reconstructed systems",
            "Anarchy",
            "Asteroid base",
            "Basilisk Tissue Sample",
            "Brain Tree",
            "CO₂ geysers, Ammonia geysers, Methane geysers, Nitrogen geysers, Helium geysers, or Silicate-vapour geysers",
            "Candidate for terraforming",
            "Codex feature",
            "Codex reference",
            "Component materials",
            "Composition Scanner",
            "Coriolis Starport",
            "Cyclops Tissue Sample",
            "Data Link Scanner",
            "Draft building",
            "Failed",
            "Fixed",
            "Foods",
            "Gimballed",
            "Green Gas Giant criteria",
            "Guardian published surveys",
            "Guardian site index",
            "Guardian site indexes and surveys",
            "Guardian site templates",
            "Heliostatic furnaces",
            "High Security",
            "High-metal-content or Rocky",
            "High-metal-content, Rocky, or Rocky ice",
            "Icy ground",
            "Inara event",
            "Inara events",
            "Industrial materials",
            "Journals",
            "Lawless",
            "Legal drugs",
            "Local markets",
            "Low Security",
            "Machinery",
            "Map alignment offset",
            "Matching Codex feature",
            "Medicines",
            "Medium Security",
            "Medusa Tissue Sample",
            "Metal-bearing ground",
            "Metal-rich or High-metal-content",
            "Metal-rich or Rocky",
            "Metal-rich, High-metal-content, or Rocky ice",
            "Metal-rich, Rocky, or Rocky ice",
            "More common in white dwarf systems",
            "More common in white dwarf systems on bodies with Iron magma",
            "Multiple",
            "Mutom imager",
            "No landing pads",
            "No published survey",
            "None required",
            "Obelisk groups",
            "Ocellus Starport",
            "One",
            "Only found where Platinum is present",
            "Orbis Starport",
            "Pad unknown",
            "Planetary Outpost",
            "Planetary Port",
            "Point-of-interest status",
            "Preparing verified backup",
            "Primary port",
            "Raven system nicknames",
            "Raw points of interest",
            "Reading journals",
            "Relic heading",
            "Relic tower heading",
            "Remaining depleted",
            "Remaining {0}%",
            "Results",
            "Rocky / volcanic ground",
            "Rocky ground",
            "Rocky ice",
            "Rocky or Rocky ice",
            "Surface location",
            "System Colonisation Ship",
            "System files",
            "Terrain enrichment systems",
            "Textiles",
            "Trace iron in body composition",
            "Trace yttrium in body composition",
            "Turreted",
            "Two",
            "Unknown genus",
            "Volcanic gemstones",
            "Waste",
            "Weapons",
            "a different title and no carrier image",
            "a different title",
            "at bearing {0}°, {1} km from your position",
            "at your current position",
            "beta or alpha game client data is not uploaded to live EDDN",
            "biology criteria",
            "companion file",
            "human settlement templates",
            "journal event",
            "journal events",
            "journal message",
            "journal messages",
            "known system addresses",
            "main star",
            "no carrier image",
            "no status text supplied",
            "parsing response",
            "preparing request",
            "reading response",
            "regional Codex candidates",
            "request failed",
            "request was rejected",
            "sending request",
            "the compressed message exceeded {0} bytes",
            "the encoded message exceeded {0} uncompressed bytes",
            "the journal event does not identify a supported companion file",
            "unknown body",
            "{0} projects",
            "{0}.json contained a different event",
            "{0}.json could not be read",
            "{0}.json did not have a valid timestamp",
            "{0}.json did not match the event's MarketID",
            "{0}.json was newer than the journal event window",
            "{0}.json was not found",
            "{0}.json was older than the journal event",
        ];

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

        /// <summary>
        /// A sentence such as "Ignored {0} because it is empty.", "'{0}' is not supported." or "Could not read {0}: {1}".
        /// </summary>
        private static readonly Regex Sentence = new(
            @"^(?:[A-Z]|'?\{\d+\})(?=.*[a-z]{2,} [a-z{(]).*(?:[.!?]|[.:] ?\{\d+\}|\.\.\.)$",
            RegexOptions.Compiled,
            RegexTimeout
        );
        private static readonly Regex LogCall = new("(?<![Cc]ata)[Ll]og", RegexOptions.Compiled, RegexTimeout);
        private static readonly Regex SqlStatement = new(
            @"\b(?:SELECT|INSERT|UPDATE|DELETE FROM|CREATE|PRAGMA)\b",
            RegexOptions.Compiled,
            RegexTimeout
        );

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

        private static readonly Regex Placeholder = new(@"\{\d+\}", RegexOptions.Compiled, RegexTimeout);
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
            ExtractCoreStatusTexts(entries);
            ExtractRingMiningReference(entries);
            ExtractChatCommands(entries);
            string[] additionalSpanshVolcanismLabels =
            [
                "Major Water Geysers",
                "Major Water Magma",
                "Minor Ammonia Magma",
                "Minor Methane Magma",
                "Minor Nitrogen Magma",
                "Minor Water Geysers",
                "Minor Water Magma",
                "Water Geysers",
                "Water Magma",
            ];
            foreach (string label in additionalSpanshVolcanismLabels)
            {
                Add(
                    entries,
                    label,
                    Path.Combine(repositoryRoot, "tools", "SrvSurvey.LocalizationTool", "Program.cs"),
                    "spansh"
                );
            }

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
                    // This list repeats texts of other files. It must not keep a text that nothing shows any more.
                    .Where(path =>
                        !string.Equals(Path.GetFileName(path), "LocalizationBlanks.cs", StringComparison.Ordinal)
                    )
                    .OrderBy(path => Path.GetRelativePath(root, path).Replace('\\', '/'), StringComparer.Ordinal)
            )
            {
                SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(File.ReadAllText(path));
                SyntaxNode syntaxRoot = syntaxTree.GetRoot();

                foreach (string text in FindTexts(syntaxRoot, _ => true))
                {
                    Add(entries, text, path, "csharp");
                }
            }
        }

        /// <summary>
        /// Extracts the status sentences that Core returns to the interface. Exception messages are left out: they
        /// give the technical reason after a translated sentence.
        /// </summary>
        private void ExtractCoreStatusTexts(IDictionary<string, LocalizationSourceEntry> entries)
        {
            string root = Path.Combine(repositoryRoot, "src", "SrvSurvey.Core");
            HashSet<string> missingLabels = CoreLabels.ToHashSet(StringComparer.Ordinal);
            foreach (
                string path in Directory
                    .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                    .Where(path => !IsBuildOutput(path))
                    .OrderBy(path => Path.GetRelativePath(root, path).Replace('\\', '/'), StringComparer.Ordinal)
            )
            {
                SyntaxNode syntaxRoot = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot();
                string name = Path.GetRelativePath(root, path).Replace('\\', '/');
                foreach (string label in FindTexts(syntaxRoot, _ => true).Where(CoreLabels.Contains))
                {
                    missingLabels.Remove(label);
                    Add(entries, label, path, "core");
                }

                if (CoreFilesWithoutInterfaceText.Any(file => name.StartsWith(file, StringComparison.Ordinal)))
                {
                    continue;
                }

                foreach (
                    string text in FindTexts(syntaxRoot, expression => !IsTechnicalText(expression))
                        .Where(text => Sentence.IsMatch(text) && !SqlStatement.IsMatch(text))
                )
                {
                    Add(entries, text, path, "core");
                }
            }

            if (missingLabels.Count > 0)
            {
                throw new InvalidOperationException(
                    "These labels are no longer in SrvSurvey.Core: " + string.Join(", ", missingLabels.Order())
                );
            }
        }

        private static bool IsTechnicalText(ExpressionSyntax expression) =>
            expression
                .Ancestors()
                .Any(ancestor =>
                    ancestor is ThrowStatementSyntax or ThrowExpressionSyntax
                    || ancestor is ObjectCreationExpressionSyntax created
                        && created.Type.ToString().EndsWith("Exception", StringComparison.Ordinal)
                    || ancestor is InvocationExpressionSyntax invocation
                        && LogCall.IsMatch(invocation.ToString().Split('(')[0])
                );

        private static IEnumerable<string> FindTexts(SyntaxNode root, Func<ExpressionSyntax, bool> include)
        {
            foreach (ExpressionSyntax expression in root.DescendantNodes().OfType<ExpressionSyntax>())
            {
                if (
                    IsNestedStringExpression(expression)
                    || !TryCreateTemplate(expression, out string template)
                    || !include(expression)
                )
                {
                    continue;
                }

                foreach (string line in SplitLines(template))
                {
                    if (TryNormalize(line, out string text))
                    {
                        yield return text;
                    }
                }
            }
        }

        /// <summary>The app translates each line of a text on its own, so the blanks of each line start at zero.</summary>
        private static IEnumerable<string> SplitLines(string template)
        {
            if (template.Contains('\r'))
            {
                // Only network and file contents set their line endings.
                return [];
            }

            if (!template.Contains('\n'))
            {
                return [template];
            }

            return template
                .Split('\n')
                .Select(line =>
                {
                    int index = 0;
                    return Placeholder.Replace(line, _ => $"{{{index++}}}");
                });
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
                    if (literalValue.Count(character => character == '\n') > 2)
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
