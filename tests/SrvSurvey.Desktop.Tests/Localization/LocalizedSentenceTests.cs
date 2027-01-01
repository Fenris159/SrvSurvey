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

    [Fact]
    public void BodyDetailsTranslateVolcanismOutsideThePreferredGeology()
    {
        Assert.Equal(
            "1: Eisiger Himmelskörper, 0.20 g, 50 ls, Kleineres Wassermagma",
            LocalizationCatalog.Translate("1: Icy body, 0.20 g, 50 ls, Minor Water Magma")
        );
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

    /// <summary>Every line of a note stays as written, also one that reads like a text of the app.</summary>
    [Fact]
    public void ACopiedNoteWithSeveralLinesIsNotTranslated()
    {
        const string note = "missing totem at west ramp\r\nUnknown\nThe journal line is empty.";
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);

            string shown = LocalizationCatalog.Translate($"Copied note: {note}");

            Assert.EndsWith(note, shown, StringComparison.Ordinal);
            Assert.False(shown.StartsWith("Copied", StringComparison.Ordinal));
        }
    }

    /// <summary>A single word or a few common words in a line or a sentence can be a name.</summary>
    [Theory]
    [InlineData("Unknown\nSolace at Dawn")]
    [InlineData("My map. Unknown")]
    [InlineData("Gold\nWater")]
    public void NamesInLinesAndSentencesStayAsWritten(string text)
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);

            Assert.Equal(text, LocalizationCatalog.Translate(text));
        }
    }

    /// <summary>Players choose the names of commanders, ships and carriers, and the game chooses place names.</summary>
    [Theory]
    [InlineData("Solace at Dawn")]
    [InlineData("Pride of Sol · Anaconda")]
    [InlineData("Ghost ships")]
    [InlineData("Death star")]
    [InlineData("Queen of Spades (XBH-42Z)")]
    [InlineData("Light from Achenar")]
    [InlineData("Nothing remaining")]
    [InlineData("Cat on Mars")]
    public void NamesThatReadLikeAShortTextStayAsWritten(string name)
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);

            Assert.Equal(name, LocalizationCatalog.Translate(name));
        }
    }

    [Theory]
    [InlineData("3 ships")]
    [InlineData("1,234 remaining")]
    [InlineData("2 of 5 selected")]
    [InlineData("4.5 ly from Pride of Sol")]
    [InlineData("Primary text opacity")]
    public void ShortTextsWithANumberOrALabelAreTranslated(string source)
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);

            Assert.NotEqual(source, LocalizationCatalog.Translate(source));
        }
    }

    [Fact]
    public void AShortTextIsTranslatedWhereItIsBuilt()
    {
        Assert.Equal("K Stern", LocalizationCatalog.TranslateTemplate("{0} star", "K"));
        LocalizationCatalog.Initialize("en");
        Assert.Equal("K star", LocalizationCatalog.TranslateTemplate("{0} star", "K"));
    }

    /// <summary>A button shows its text in a second control, which translates what it gets once more.</summary>
    [Theory]
    [InlineData("Map the stars")]
    [InlineData("Waiting for Godot")]
    public void AFinishedTextIsNotTranslatedAgain(string name)
    {
        string shown = LocalizationCatalog.Translate($"Saved {name}.");

        Assert.Equal($"{name} gespeichert.", shown);
        Assert.Equal(shown, LocalizationCatalog.Translate(shown));
    }

    [Theory]
    [InlineData("en", "Saved Depot {1} for Python.")]
    [InlineData("de", "Depot {1} für Python gespeichert.")]
    public void BracesInANameStayAsWritten(string language, string expected)
    {
        LocalizationCatalog.Initialize(language);

        Assert.Equal(expected, LocalizationCatalog.TranslateTemplate("Saved {0} for {1}.", "Depot {1}", "Python"));
    }

    [Fact]
    public void AFilePathInALimitMessageStaysAsWritten()
    {
        const string path = "/home/a/routes/F1/Trip at dawn.json";
        string shown = LocalizationCatalog.Translate(
            $"The portable profile value limit of 5 was exceeded by {path}. Large JSON files in systems or mining-search-cache can exceed this limit."
        );

        Assert.Contains(path, shown, StringComparison.Ordinal);
        Assert.DoesNotContain("exceeded", shown, StringComparison.Ordinal);
    }

    /// <summary>A name can end like a sentence and begin like a text of the app, such as "Map {0}".</summary>
    [Theory]
    [InlineData("Saved {0}.", "Map the stars!")]
    [InlineData("Saved {0}.", "The journal line is empty.")]
    [InlineData("Saved {0}.", "Trip for Canonn")]
    [InlineData("Saved {0}.", "Colonia (return)")]
    [InlineData("Saved {0}.", "Waiting for Godot")]
    [InlineData("Discovered by {0}", "Life on Mars")]
    [InlineData("Copied system name: {0}", "Map the stars!")]
    [InlineData("Copied system name: {0}", "Rename the old world!")]
    [InlineData("Copied system name: {0}", "Waiting for Godot!")]
    [InlineData("Active journey: {0}.", "Waiting for Godot!")]
    [InlineData("Loaded journey: {0}.", "Waiting for Godot!")]
    [InlineData("Loaded journey: {0}.", "Up! Waiting for Godot")]
    [InlineData("Commander: {0}", "Waiting for Godot!")]
    [InlineData("Current system: {0}", "Waiting for Godot!")]
    [InlineData("Selected entries: {0}", "Waiting for Godot!")]
    public void ANameThatReadsLikeASentenceStaysAsWritten(string template, string name)
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);

            Assert.Equal(
                LocalizationCatalog.FindExactTranslation(template)!.Replace("{0}", name, StringComparison.Ordinal),
                LocalizationCatalog.Translate(template.Replace("{0}", name, StringComparison.Ordinal))
            );
        }
    }

    [Theory]
    [InlineData("Export failed: {0}")]
    [InlineData("Raven project sync skipped squadron cargo diff: {0}")]
    [InlineData("Quest catalog: {0}")]
    [InlineData("Could not save the sync setting. {0}")]
    [InlineData("{0} No files were changed.")]
    public void TheReasonInAMessageIsTranslated(string template)
    {
        const string reason = "The journal line is empty.";
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);

            Assert.Equal(
                LocalizationCatalog
                    .FindExactTranslation(template)!
                    .Replace("{0}", LocalizationCatalog.Translate(reason), StringComparison.Ordinal),
                LocalizationCatalog.Translate(template.Replace("{0}", reason, StringComparison.Ordinal))
            );
        }
    }

    /// <summary>An inserted text is not searched again, so its length cannot use up the memory for nested calls.</summary>
    [Fact]
    public void AMessageWithRepeatedWordsDoesNotNestWithoutEnd()
    {
        string cause = string.Concat(Enumerable.Repeat("Could not open browser: ", 200)) + "The disk is full.";

        string shown = LocalizationCatalog.Translate("Could not open browser: " + cause);

        Assert.EndsWith("Could not open browser: The disk is full.", shown, StringComparison.Ordinal);
        Assert.False(shown.StartsWith("Could", StringComparison.Ordinal));
    }

    /// <summary>
    /// A log has far more lines than any text of the app. Its many separators must not start a search that takes so
    /// long that it ends with an error.
    /// </summary>
    [Theory]
    [InlineData(" - 1 x 2", 600)]
    [InlineData("12:00: Update - 1 x 2\n", 30)]
    [InlineData("12:00: Update failed - 1 x 2\n", 20_000)]
    public void ALogIsShownAsItIs(string entry, int count)
    {
        string log = string.Concat(Enumerable.Repeat(entry, count));

        Assert.Equal(log, LocalizationCatalog.Translate(log));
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
    [InlineData(
        "'Hämatit' is not a supported surface-mining commodity. See Surface Mining > Hotspot List for accepted names."
    )]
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
            LocalizationBlanks.ListedTexts,
            text => Assert.NotNull(LocalizationCatalog.FindExactTranslation(text))
        );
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
