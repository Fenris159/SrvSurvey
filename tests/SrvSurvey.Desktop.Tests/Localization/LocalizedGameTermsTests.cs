using System.Reflection;
using System.Text.Json;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.Tests.Localization;

[Collection(LocalizationTestCollection.Name)]
public sealed class LocalizedGameTermsTests : IDisposable
{
    private static readonly string[] TranslatedLanguages = ["de", "es", "fr", "pt-BR", "ru", "zh-Hans"];

    /// <summary>Words that show the wrong sense was chosen, such as firewood for data logs.</summary>
    [Theory]
    [InlineData("BEARING", "LAGER|COJINETE|ROULEMENT|ROLAMENTO|ПОДШИПНИК|轴承")]
    [InlineData("PAD", "UNTERLAGE|ALMOHADILLA|TAMPON|ALMOFADA|ПОДУШКА|垫")]
    [InlineData("RIGS", "GRÉEMENT|TAKELAGE|APAREJO|ОСНАСТК|索具")]
    [InlineData("12 / 28 logs", "HOLZ|TRONCO|BÛCHE|RONDIN|БРЕВЕН|原木|木")]
    [InlineData("Show hops only", "HOPFEN|LÚPULO|HOUBLON|ХМЕЛ|啤酒花")]
    [InlineData("Suit not reported", "KLAGE|DEMANDA|PROCÈS|PROCESSO|ИСК|诉讼")]
    [InlineData("APPROACH", "ANSATZ|ENFOQUE|DÉMARCHE|ПОДХОД|方法")]
    [InlineData("Colonisation Plotter", "VERSCHWÖRER|CONSPIRADOR|COMPLOTEUR|ЗАГОВОР|阴谋")]
    [InlineData("LIVE", "LEBEN|VIVIR|VIVRE|VIVER|ЖИТЬ|居住")]
    [InlineData("Right", "RICHTIG|CORRECTO|CORRECT|CERTO|ПРАВИЛЬНО|正确")]
    [InlineData("File", "ABLEGEN|PRESENTAR|DÉPOSER|ПОДАТЬ")]
    [InlineData("Current:", "STRÖMUNG|CORRIENTE|COURANT|CORRENTE|电流")]
    [InlineData("Rings:", "JONGL")]
    public void GameTermsDoNotUseAnUnrelatedMeaning(string source, string mistakes)
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);
            string translation = LocalizationCatalog.Translate(source).ToUpperInvariant();

            Assert.DoesNotContain(
                mistakes.Split('|'),
                mistake => translation.Contains(mistake, StringComparison.Ordinal)
            );
        }
    }

    [Theory]
    [InlineData("Alliance Chieftain")]
    [InlineData("Anaconda")]
    [InlineData("Imperial Cutter")]
    [InlineData("Spansh")]
    [InlineData("Ram Tah")]
    public void ShipsServicesAndPeopleKeepTheirNames(string name)
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);

            Assert.Equal(name, LocalizationCatalog.Translate(name));
        }
    }

    [Theory]
    [InlineData("1,842 ls", "ls")]
    [InlineData("2.84 g", "g")]
    public void UnitsAreNotSpelledOutAsOtherUnits(string source, string unit)
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);

            Assert.EndsWith(unit, LocalizationCatalog.Translate(source), StringComparison.Ordinal);
        }
    }

    /// <summary>The older catalog matches loosely, so it must not hide an entry written for the exact text.</summary>
    [Fact]
    public void TheEntryForTheExactTextWinsOverTheOlderCatalog()
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);
            foreach ((string source, string translation) in ReadApplicationCatalog(language))
            {
                Assert.Equal(translation, LocalizationCatalog.FindExactTranslation(source));
            }
        }
    }

    [Theory]
    [InlineData("1 saved route", "Gespeicherte Routen: 1")]
    [InlineData("3 saved routes", "Gespeicherte Routen: 3")]
    [InlineData("Loaded 2 saved boxel searches.", "Geladene gespeicherte Boxel-Suchen: 2.")]
    [InlineData("3 Platinum hotspots · Pristine", "Platin-Hotspots: 3 · Pristine")]
    [InlineData(
        "Journal data enriched 4 Raven site entries locally.",
        "Lokal mit Journaldaten ergänzte Raven-Standorteinträge: 4."
    )]
    public void EnglishPluralEndingsAreNotCarriedOver(string source, string expected)
    {
        LocalizationCatalog.Initialize("de");

        Assert.Equal(expected, LocalizationCatalog.Translate(source));
    }

    [Theory]
    [InlineData("Sorted by {0} descending", "site ID")]
    [InlineData("Sorted by {0} ascending", "body")]
    [InlineData("Toggle {0} 2x to confirm.", "the landing gear")]
    public void WordsTheAppInsertsIntoASentenceAreTranslated(string template, string inserted)
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);
            string? sentence = LocalizationCatalog.FindExactTranslation(template);
            string? word = LocalizationCatalog.FindExactTranslation(inserted);

            Assert.NotEqual(inserted, word);
            Assert.Equal(
                sentence?.Replace("{0}", word, StringComparison.Ordinal),
                LocalizationCatalog.Translate(template.Replace("{0}", inserted, StringComparison.Ordinal))
            );
        }
    }

    [Fact]
    public void AdditionsWithTheirOwnNumbersAreTranslated()
    {
        LocalizationCatalog.Initialize("de");

        Assert.Equal(
            "1.200 verbleibend | 3 Fahrten mit diesem Schiff",
            LocalizationCatalog.Translate("1.200 remaining | 3 trips in this ship")
        );
    }

    /// <summary>Names, file names, and quoted text can equal a catalog entry and must still be shown as they are.</summary>
    [Theory]
    [InlineData("EDSM synchronization is enabled for {0}.", "Journal")]
    [InlineData("EDSM synchronization is enabled for {0}.", "journal")]
    [InlineData("EDSM synchronization is enabled for {0}.", "Lead")]
    [InlineData("Saved '{0}' with banner", "site ID")]
    [InlineData("Exported {0} route files to {1}.", "/home/route")]
    public void NamesInsideASentenceAreNotTranslated(string template, string name)
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);
            string source = template.Replace("{0}", name, StringComparison.Ordinal);

            Assert.Contains(name, LocalizationCatalog.Translate(source), StringComparison.Ordinal);
            Assert.NotEqual(source, LocalizationCatalog.Translate(source));
        }
    }

    public void Dispose()
    {
        LocalizationCatalog.Initialize("en");
    }

    private static (string Source, string Translation)[] ReadApplicationCatalog(string language)
    {
        Assembly assembly = typeof(LocalizationCatalog).Assembly;
        using Stream stream = assembly.GetManifestResourceStream(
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
