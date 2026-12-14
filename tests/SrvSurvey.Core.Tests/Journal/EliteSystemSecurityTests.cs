using System.Net;
using System.Text.Json;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Tests.Journal;

public sealed class EliteSystemSecurityTests
{
    public static TheoryData<string?, string[]> SpanshSecurityFilterCases { get; } =
        new()
        {
            { null, [] },
            { "", [] },
            { "   ", [] },
            { "Any", [] },
            { " any ", [] },
            { "High", ["High"] },
            { "High Security", ["High"] },
            { "$SYSTEM_SECURITY_high;", ["High"] },
            { "Medium", ["Medium"] },
            { "Medium Security", ["Medium"] },
            { "$SYSTEM_SECURITY_medium;", ["Medium"] },
            { "Low", ["Low"] },
            { "Low Security", ["Low"] },
            { "$SYSTEM_SECURITY_low;", ["Low"] },
            { "Un-Policed", ["Anarchy", "Un-Policed", "Lawless"] },
            { "Unpoliced", ["Anarchy", "Un-Policed", "Lawless"] },
            { "Anarchy", ["Anarchy", "Un-Policed", "Lawless"] },
            { "Lawless", ["Anarchy", "Un-Policed", "Lawless"] },
            { "None", ["Anarchy", "Un-Policed", "Lawless"] },
            { "$GAlAXY_MAP_INFO_state_anarchy;", ["Anarchy", "Un-Policed", "Lawless"] },
            { "$GALAXY_MAP_INFO_state_lawless;", ["Anarchy", "Un-Policed", "Lawless"] },
            { "Low Criminal", ["Low Criminal", "$GALAXY_MAP_SECURITY_low_criminal;"] },
            { "$GALAXY_MAP_SECURITY_low_criminal;", ["Low Criminal", "$GALAXY_MAP_SECURITY_low_criminal;"] },
            { "Medium Criminal", ["Medium Criminal", "$GALAXY_MAP_SECURITY_medium_criminal;"] },
            { "$GALAXY_MAP_SECURITY_medium_criminal;", ["Medium Criminal", "$GALAXY_MAP_SECURITY_medium_criminal;"] },
            { "High Criminal", ["High Criminal", "$GALAXY_MAP_SECURITY_high_criminal;"] },
            { "$GALAXY_MAP_SECURITY_high_criminal;", ["High Criminal", "$GALAXY_MAP_SECURITY_high_criminal;"] },
            { "  Custom Band  ", ["Custom Band"] },
        };

    public static TheoryData<string?, string[]> SpanshGovernmentFilterCases { get; } =
        new()
        {
            { null, [] },
            { "", [] },
            { "   ", [] },
            { "Any", [] },
            { " any ", [] },
            { "Criminal", ["Anarchy", "Criminal"] },
            { "Anarchy", ["Anarchy", "Criminal"] },
            { "$government_Anarchy;", ["Anarchy", "Criminal"] },
            { "  Democracy  ", ["Democracy"] },
            { "$government_Corporate;", ["$government_Corporate;"] },
        };

    [Fact]
    public void DisplayNamesAndFilterOptionsListAllSevenCanonicalLevels()
    {
        Assert.Equal(
            [
                EliteSystemSecurity.High,
                EliteSystemSecurity.Medium,
                EliteSystemSecurity.Low,
                EliteSystemSecurity.UnPoliced,
                EliteSystemSecurity.LowCriminal,
                EliteSystemSecurity.MediumCriminal,
                EliteSystemSecurity.HighCriminal,
            ],
            EliteSystemSecurity.DisplayNames
        );
        Assert.Equal(
            [
                "Any",
                EliteSystemSecurity.High,
                EliteSystemSecurity.Medium,
                EliteSystemSecurity.Low,
                EliteSystemSecurity.UnPoliced,
                EliteSystemSecurity.LowCriminal,
                EliteSystemSecurity.MediumCriminal,
                EliteSystemSecurity.HighCriminal,
            ],
            EliteSystemSecurity.FilterOptions
        );
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("$SYSTEM_SECURITY_high;", EliteSystemSecurity.High)]
    [InlineData("$system_security_high;", EliteSystemSecurity.High)]
    [InlineData("High", EliteSystemSecurity.High)]
    [InlineData("  high security  ", EliteSystemSecurity.High)]
    [InlineData("$SYSTEM_SECURITY_medium;", EliteSystemSecurity.Medium)]
    [InlineData("Medium", EliteSystemSecurity.Medium)]
    [InlineData("Medium Security", EliteSystemSecurity.Medium)]
    [InlineData("$SYSTEM_SECURITY_low;", EliteSystemSecurity.Low)]
    [InlineData("Low", EliteSystemSecurity.Low)]
    [InlineData("Low Security", EliteSystemSecurity.Low)]
    [InlineData("$GAlAXY_MAP_INFO_state_anarchy;", EliteSystemSecurity.UnPoliced)]
    [InlineData("$GALAXY_MAP_INFO_state_anarchy;", EliteSystemSecurity.UnPoliced)]
    [InlineData("$GALAXY_MAP_INFO_state_lawless;", EliteSystemSecurity.UnPoliced)]
    [InlineData("Un-Policed", EliteSystemSecurity.UnPoliced)]
    [InlineData("unpoliced", EliteSystemSecurity.UnPoliced)]
    [InlineData("Anarchy", EliteSystemSecurity.UnPoliced)]
    [InlineData("Lawless", EliteSystemSecurity.UnPoliced)]
    [InlineData("None", EliteSystemSecurity.UnPoliced)]
    [InlineData("$GALAXY_MAP_SECURITY_low_criminal;", EliteSystemSecurity.LowCriminal)]
    [InlineData("low criminal", EliteSystemSecurity.LowCriminal)]
    [InlineData("$GALAXY_MAP_SECURITY_medium_criminal;", EliteSystemSecurity.MediumCriminal)]
    [InlineData("Medium Criminal", EliteSystemSecurity.MediumCriminal)]
    [InlineData("$GALAXY_MAP_SECURITY_high_criminal;", EliteSystemSecurity.HighCriminal)]
    [InlineData("HIGH CRIMINAL", EliteSystemSecurity.HighCriminal)]
    [InlineData("  Custom Security  ", "Custom Security")]
    public void NormalizeDisplayMapsAllKnownTokensAliasesAndFallbackValues(string? raw, string expected)
    {
        Assert.Equal(expected, EliteSystemSecurity.NormalizeDisplay(raw));
    }

    [Theory]
    [InlineData("Un-Policed", "Anarchy", true)]
    [InlineData("Anarchy", "$GAlAXY_MAP_INFO_state_anarchy;", true)]
    [InlineData("Un-Policed", "$GALAXY_MAP_INFO_state_lawless;", true)]
    [InlineData("High Security", "High", true)]
    [InlineData("Medium", "$SYSTEM_SECURITY_medium;", true)]
    [InlineData("Low", "Low Security", true)]
    [InlineData("Low Criminal", "$GALAXY_MAP_SECURITY_low_criminal;", true)]
    [InlineData("Medium Criminal", "$GALAXY_MAP_SECURITY_medium_criminal;", true)]
    [InlineData("High Criminal", "$GALAXY_MAP_SECURITY_high_criminal;", true)]
    [InlineData(null, "   ", true)]
    [InlineData("", "", true)]
    [InlineData("High", "", false)]
    [InlineData("", "High", false)]
    [InlineData("Un-Policed", "Low Criminal", false)]
    [InlineData("High", "High Criminal", false)]
    [InlineData("Custom", "custom", true)]
    [InlineData("Custom", "Other", false)]
    public void MatchesComparesCanonicalSecurityStatesCaseInsensitively(string? expected, string? actual, bool matches)
    {
        Assert.Equal(matches, EliteSystemSecurity.Matches(expected, actual));
    }

    [Theory]
    [MemberData(nameof(SpanshSecurityFilterCases))]
    public void GetSpanshFilterValuesExpandsMultiTokenLevelsAndOmitsAny(string? input, string[] expected)
    {
        Assert.Equal(expected, EliteSystemSecurity.GetSpanshFilterValues(input));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("Democracy", false)]
    [InlineData("$government_Democracy;", false)]
    [InlineData("Corporate", false)]
    [InlineData("$government_Anarchy;", true)]
    [InlineData("$GOVERNMENT_ANARCHY;", true)]
    [InlineData(" $government_Anarchy; ", true)]
    [InlineData("Anarchy", true)]
    [InlineData("anarchy", true)]
    [InlineData(" Anarchy ", true)]
    [InlineData("Criminal", true)]
    [InlineData("criminal", true)]
    [InlineData(" Criminal ", true)]
    public void IsCriminalGovernmentRecognizesAnarchyAndCriminalTokens(string? raw, bool expected)
    {
        Assert.Equal(expected, EliteSystemSecurity.IsCriminalGovernment(raw));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("$government_Anarchy;", EliteSystemSecurity.CriminalGovernment)]
    [InlineData("Anarchy", EliteSystemSecurity.CriminalGovernment)]
    [InlineData("criminal", EliteSystemSecurity.CriminalGovernment)]
    [InlineData(" Criminal ", EliteSystemSecurity.CriminalGovernment)]
    [InlineData("  Democracy  ", "Democracy")]
    [InlineData("$government_Corporate;", "$government_Corporate;")]
    public void NormalizeGovernmentDisplayMapsCriminalAliasesAndTrimsOthers(string? raw, string expected)
    {
        Assert.Equal(expected, EliteSystemSecurity.NormalizeGovernmentDisplay(raw));
    }

    [Theory]
    [InlineData("Criminal", "Anarchy", true)]
    [InlineData("Anarchy", "$government_Anarchy;", true)]
    [InlineData("Criminal", "$government_Anarchy;", true)]
    [InlineData("Democracy", "democracy", true)]
    [InlineData(null, "   ", true)]
    [InlineData("Criminal", "Democracy", false)]
    [InlineData("Criminal", "", false)]
    [InlineData("", "Criminal", false)]
    public void MatchesGovernmentTreatsCriminalAndAnarchyAsEquivalent(string? expected, string? actual, bool matches)
    {
        Assert.Equal(matches, EliteSystemSecurity.MatchesGovernment(expected, actual));
    }

    [Theory]
    [MemberData(nameof(SpanshGovernmentFilterCases))]
    public void GetSpanshGovernmentFilterValuesExpandsCriminalAndOmitsAny(string? input, string[] expected)
    {
        Assert.Equal(expected, EliteSystemSecurity.GetSpanshGovernmentFilterValues(input));
    }

    [Fact]
    public async Task FindSystemPageFormatsSingleAndMultiValueSecurityAndGovernmentFilters()
    {
        using var handler = new SpanshCaptureHandler();
        using var http = new HttpClient(handler);
        using var client = new MiningSearchClient(http);

        await client.FindSystemPageAsync(
            new MiningSystemQuery("Sol", 50, Security: "Any", Government: "Any"),
            CancellationToken.None
        );
        using var anyDoc = JsonDocument.Parse(handler.LastBody!);
        JsonElement anyFilters = anyDoc.RootElement.GetProperty("filters");
        Assert.False(anyFilters.TryGetProperty("security", out _));
        Assert.False(anyFilters.TryGetProperty("government", out _));

        await client.FindSystemPageAsync(
            new MiningSystemQuery("Sol", 50, Security: "High Security", Government: "Democracy"),
            CancellationToken.None
        );
        using var singleDoc = JsonDocument.Parse(handler.LastBody!);
        JsonElement singleFilters = singleDoc.RootElement.GetProperty("filters");
        JsonElement securityValue = singleFilters.GetProperty("security").GetProperty("value");
        JsonElement governmentValue = singleFilters.GetProperty("government").GetProperty("value");
        Assert.Equal(JsonValueKind.String, securityValue.ValueKind);
        Assert.Equal(EliteSystemSecurity.High, securityValue.GetString());
        Assert.Equal(JsonValueKind.String, governmentValue.ValueKind);
        Assert.Equal("Democracy", governmentValue.GetString());

        await client.FindSystemPageAsync(
            new MiningSystemQuery("Sol", 50, Security: "Un-Policed", Government: "Criminal"),
            CancellationToken.None
        );
        using var unpolicedDoc = JsonDocument.Parse(handler.LastBody!);
        JsonElement unpolicedFilters = unpolicedDoc.RootElement.GetProperty("filters");
        Assert.Equal(
            ["Anarchy", "Un-Policed", "Lawless"],
            ReadStringArray(unpolicedFilters.GetProperty("security").GetProperty("value"))
        );
        Assert.Equal(
            ["Anarchy", "Criminal"],
            ReadStringArray(unpolicedFilters.GetProperty("government").GetProperty("value"))
        );

        await client.FindSystemPageAsync(
            new MiningSystemQuery("Sol", 50, Security: "High Criminal", Government: "$government_Anarchy;"),
            CancellationToken.None
        );
        using var highCriminalDoc = JsonDocument.Parse(handler.LastBody!);
        JsonElement highCriminalFilters = highCriminalDoc.RootElement.GetProperty("filters");
        Assert.Equal(
            ["High Criminal", "$GALAXY_MAP_SECURITY_high_criminal;"],
            ReadStringArray(highCriminalFilters.GetProperty("security").GetProperty("value"))
        );
        Assert.Equal(
            ["Anarchy", "Criminal"],
            ReadStringArray(highCriminalFilters.GetProperty("government").GetProperty("value"))
        );

        await client.FindSystemPageAsync(
            new MiningSystemQuery("Sol", 50, Security: "Medium Criminal", Government: ""),
            CancellationToken.None
        );
        using var mediumCriminalDoc = JsonDocument.Parse(handler.LastBody!);
        JsonElement mediumCriminalFilters = mediumCriminalDoc.RootElement.GetProperty("filters");
        Assert.Equal(
            ["Medium Criminal", "$GALAXY_MAP_SECURITY_medium_criminal;"],
            ReadStringArray(mediumCriminalFilters.GetProperty("security").GetProperty("value"))
        );
        Assert.False(mediumCriminalFilters.TryGetProperty("government", out _));

        await client.FindSystemPageAsync(
            new MiningSystemQuery("Sol", 50, Security: "Low Criminal", Government: "Anarchy"),
            CancellationToken.None
        );
        using var lowCriminalDoc = JsonDocument.Parse(handler.LastBody!);
        JsonElement lowCriminalFilters = lowCriminalDoc.RootElement.GetProperty("filters");
        Assert.Equal(
            ["Low Criminal", "$GALAXY_MAP_SECURITY_low_criminal;"],
            ReadStringArray(lowCriminalFilters.GetProperty("security").GetProperty("value"))
        );
        Assert.Equal(
            ["Anarchy", "Criminal"],
            ReadStringArray(lowCriminalFilters.GetProperty("government").GetProperty("value"))
        );
    }

    [Fact]
    public async Task FindSystemPageNormalizesRawSpanshSecurityTokens()
    {
        const string payload = """
            {"results":[
              {"name":"Legacy Anarchy","security":"Anarchy","government":"Anarchy"},
              {"name":"Token Anarchy","security":"$GAlAXY_MAP_INFO_state_anarchy;","government":"$government_Anarchy;"},
              {"name":"Token Lawless","security":"$GALAXY_MAP_INFO_state_lawless;"},
              {"name":"Low Band","security":"$GALAXY_MAP_SECURITY_low_criminal;"},
              {"name":"Medium Band","security":"$GALAXY_MAP_SECURITY_medium_criminal;"},
              {"name":"High Band","security":"$GALAXY_MAP_SECURITY_high_criminal;"},
              {"name":"High System","security":"High Security","government":"Democracy"},
              {"name":"Blank Security"}
            ]}
            """;
        using var handler = new SpanshCaptureHandler(payload);
        using var http = new HttpClient(handler);
        using var client = new MiningSearchClient(http);

        MiningSystemPage page = await client.FindSystemPageAsync(new MiningSystemQuery("Sol"), CancellationToken.None);

        Assert.Equal(
            [
                ("Legacy Anarchy", EliteSystemSecurity.UnPoliced, "Anarchy"),
                ("Token Anarchy", EliteSystemSecurity.UnPoliced, "$government_Anarchy;"),
                ("Token Lawless", EliteSystemSecurity.UnPoliced, ""),
                ("Low Band", EliteSystemSecurity.LowCriminal, ""),
                ("Medium Band", EliteSystemSecurity.MediumCriminal, ""),
                ("High Band", EliteSystemSecurity.HighCriminal, ""),
                ("High System", EliteSystemSecurity.High, "Democracy"),
                ("Blank Security", "", ""),
            ],
            page.Systems.Select(system => (system.System, system.Security, system.Government))
        );

        IReadOnlyList<MiningSystemResult> byName = await client.FindSystemsByNameAsync(
            "Sol",
            ["High Band"],
            CancellationToken.None
        );
        Assert.Equal(
            EliteSystemSecurity.HighCriminal,
            Assert.Single(byName, system => system.System == "High Band").Security
        );
    }

    private static string[] ReadStringArray(JsonElement element)
    {
        Assert.Equal(JsonValueKind.Array, element.ValueKind);
        return element.EnumerateArray().Select(item => item.GetString() ?? "").ToArray();
    }

    private sealed class SpanshCaptureHandler(string payload = """{"results":[]}""") : HttpMessageHandler
    {
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) };
        }
    }
}
