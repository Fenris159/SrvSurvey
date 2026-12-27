using System.Text.RegularExpressions;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.Tests.Localization;

/// <summary>Status texts can hold several sentences and lines, and some come from SrvSurvey.Core.</summary>
[Collection(LocalizationTestCollection.Name)]
public sealed class LocalizedSentenceTests : IDisposable
{
    private static readonly string[] TranslatedLanguages = ["de", "es", "fr", "pt-BR", "ru", "zh-Hans"];

    public LocalizedSentenceTests()
    {
        LocalizationCatalog.Initialize("de");
    }

    [Theory]
    [InlineData(
        "Found 2 commander profile(s). The saved survey starting point is invalid for this commander and galaxy.",
        "2 Kommandantenprofil(e) gefunden. "
            + "Der gespeicherte Ausgangspunkt der Vermessung ist für diesen Kommandanten und diese Galaxie ungültig."
    )]
    [InlineData(
        "Sold: 12 CR estimated from 3 bodies. "
            + "Recorded transaction earnings: 1,234 CR. This receipt may include other systems.",
        "Sold: 12 CR geschätzt aus 3 bodies. "
            + "Erfasste Transaktionserträge: 1,234 CR. Diese Quittung kann andere Systeme umfassen."
    )]
    public void SentencesPutOneAfterTheOtherAreAllTranslated(string source, string expected)
    {
        Assert.Equal(expected, LocalizationCatalog.Translate(source));
    }

    [Fact]
    public void AWarningWithoutATranslationDoesNotHideTheResultBeforeIt()
    {
        Assert.Equal(
            "2 Kommandantenprofil(e) gefunden. The disk is full.",
            LocalizationCatalog.Translate("Found 2 commander profile(s). The disk is full.")
        );
    }

    [Fact]
    public void ASentenceOfTheAppInsideAnotherTextIsTranslated()
    {
        Assert.Equal(
            "Update 3.1 wurde zurückgesetzt; die vorherige Installation wurde wiederhergestellt. "
                + "Der neue Prozess hat keinen fehlerfreien Start bestätigt.",
            LocalizationCatalog.Translate(
                "Update 3.1 was rolled back; the previous installation was restored. "
                    + "The replacement process did not confirm healthy startup."
            )
        );
        Assert.Equal(
            LocalizationCatalog
                .Translate("Commander profiles could not be scanned: {0}")
                .Replace("{0}", LocalizationCatalog.Translate("The journal line is empty."), StringComparison.Ordinal),
            LocalizationCatalog.Translate("Commander profiles could not be scanned: The journal line is empty.")
        );
    }

    /// <summary>A few common words of the app, such as "{0} at {1}", are not enough to change someone's text.</summary>
    [Theory]
    [InlineData("Nice place to stop. Will come back later.")]
    [InlineData("Status page at home. Another at work.")]
    [InlineData("First line\nsecond line")]
    public void OtherTextWithSeveralSentencesOrLinesStaysAsWritten(string text)
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);

            Assert.Equal(text, LocalizationCatalog.Translate(text));
        }
    }

    [Theory]
    [InlineData("Estimated reward:\n42.75 M", "Geschätzte Belohnung:\n42.75 M")]
    [InlineData("Hub (L)\nGold\nPrice: 1,234 CR\nDemand: 56", "Hub (L)\nGold\nPreis: 1,234 CR\nNachfrage: 56")]
    public void EachLineIsTranslatedOnItsOwn(string source, string expected)
    {
        Assert.Equal(expected, LocalizationCatalog.Translate(source));
    }

    [Fact]
    public void AVeryLongListOfLinesIsNotTranslated()
    {
        string text = string.Join('\n', Enumerable.Repeat("Estimated reward:", 100));

        Assert.Equal(text, LocalizationCatalog.Translate(text));
    }

    /// <summary>The limit keeps the interface responsive while it draws a very long text.</summary>
    [Theory]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void OnlyALimitedNumberOfSentencesIsTranslated(int count, bool isTranslated)
    {
        string text = string.Join(' ', Enumerable.Repeat("The journal line is empty.", count));
        string expected = isTranslated
            ? string.Join(' ', Enumerable.Repeat("Die Journalzeile ist leer.", count))
            : text;

        Assert.Equal(expected, LocalizationCatalog.Translate(text));
    }

    [Fact]
    public void JoinedSentencesLeaveOutMissingOnes()
    {
        Assert.Equal(
            "Die Journalzeile ist leer. /tmp/a",
            LocalizationCatalog.JoinSentences("The journal line is empty.", null, " ", " /tmp/a")
        );
        Assert.Equal(string.Empty, LocalizationCatalog.JoinSentences(null, string.Empty));
    }

    /// <summary>SrvSurvey.Core writes these texts and cannot translate them itself.</summary>
    [Theory]
    [InlineData("No latitude/longitude pair was found in the clipboard text.")]
    [InlineData("Guided survey moved to waypoint 2 of 5.")]
    [InlineData("Discord denied this webhook access to the channel.")]
    [InlineData("EDSM rejected 3 event(s) with HTTP 400 (Bad Request).")]
    [InlineData("Dock at a colonisation construction site first.")]
    [InlineData("Settlement 7 has a heading but no known subtype.")]
    [InlineData("Remaining 40%")]
    [InlineData("Gimballed")]
    [InlineData("Metal-rich or Rocky")]
    [InlineData("Preparing verified backup")]
    [InlineData("Activating reconstructed systems")]
    public void MessagesAndLabelsOfTheCoreLibraryAreTranslated(string source)
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);

            Assert.NotEqual(source, LocalizationCatalog.Translate(source));
        }
    }

    [Theory]
    [InlineData(
        "Added Ruby (High amount, Low density) at your current position. Map: Home",
        "Rubin hinzugefügt (Menge: Hoch, Dichte: Niedrig), an Ihrer aktuellen Position. Karte: Home"
    )]
    [InlineData(
        "EDDN skipped Docked: Market.json was older than the journal event.",
        "EDDN hat Docked übersprungen: Market.json war älter als das Journalereignis."
    )]
    [InlineData(
        "Catalogs updated this session: Codex reference, biology criteria",
        "In dieser Sitzung aktualisierte Kataloge: Codex-Referenz, Biologiekriterien"
    )]
    public void LabelsInsideAStatusTextAreTranslated(string source, string expected)
    {
        Assert.Equal(expected, LocalizationCatalog.Translate(source));
    }

    [Fact]
    public void EveryTextWithALabelBlankExistsAndHasThatBlank()
    {
        Assert.NotEmpty(LocalizationBlanks.AllLabels);
        Assert.All(
            LocalizationBlanks.AllLabels,
            entry =>
            {
                Assert.NotNull(LocalizationCatalog.FindExactTranslation(entry.Key));
                Assert.NotEmpty(entry.Value);
                Assert.All(entry.Value, blank => Assert.Matches(Regex.Escape("{" + blank + "}"), entry.Key));
            }
        );
    }

    public void Dispose()
    {
        LocalizationCatalog.Initialize("en");
    }
}
