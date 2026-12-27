using System.Reflection;
using System.Text.Json;
using SrvSurvey.Core.Mining;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.Localization;

[Collection(LocalizationTestCollection.Name)]
public sealed class LocalizedGameTermsTests : IDisposable
{
    private static readonly string[] TranslatedLanguages = ["de", "es", "fr", "pt-BR", "ru", "zh-Hans"];

    private static readonly string[] SortTexts = ["Sorted by {0} ascending", "Sorted by {0} descending"];

    private static readonly Dictionary<string, string> SortLabels = new()
    {
        ["Id"] = "site ID",
        ["System"] = "system",
        ["Body"] = "body",
        ["Distance"] = "system distance",
        ["Arrival"] = "arrival distance",
        ["Visited"] = "last visit",
        ["Type"] = "site type",
        ["Index"] = "site index",
        ["Images"] = "images",
        ["Survey"] = "survey completion",
        ["RamTah"] = "Ram Tah logs",
        ["Notes"] = "notes",
    };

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
    [InlineData(
        "Journal data enriched 4 Raven site entries locally.",
        "Lokal mit Journaldaten ergänzte Raven-Standorteinträge: 4."
    )]
    public void EnglishPluralEndingsAreNotCarriedOver(string source, string expected)
    {
        LocalizationCatalog.Initialize("de");

        Assert.Equal(expected, LocalizationCatalog.Translate(source));
    }

    /// <summary>A species name can end in letters that look like an English plural ending.</summary>
    [Theory]
    [InlineData("Clypeus Lacrimam - Maroon")]
    [InlineData("Fonticulua Campestris - Lime")]
    public void SpeciesNamesKeepTheirLastLetters(string name)
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);

            Assert.Equal(name, LocalizationCatalog.Translate(name));
        }
    }

    [Fact]
    public void EverySortColumnIsTranslatedInTheSortText()
    {
        string root = Directory.CreateTempSubdirectory("SrvSurvey-SortText-").FullName;
        try
        {
            var viewModel = new GuardianViewModel(root);
            foreach (string language in TranslatedLanguages)
            {
                LocalizationCatalog.Initialize(language);
                Assert.All(
                    SortLabels,
                    column =>
                    {
                        string label = LocalizationCatalog.Translate(column.Value);

                        // French and others share a few of these words with English; German shares none.
                        Assert.False(language == "de" && label == column.Value, column.Value);
                        viewModel.SortSitesCommand.Execute(column.Key);
                        string firstDirection = LocalizationCatalog.Translate(viewModel.SortStatusText);
                        viewModel.SortSitesCommand.Execute(column.Key);
                        string secondDirection = LocalizationCatalog.Translate(viewModel.SortStatusText);

                        Assert.Equal(
                            SortTexts
                                .Select(template =>
                                    LocalizationCatalog
                                        .FindExactTranslation(template)!
                                        .Replace("{0}", label, StringComparison.Ordinal)
                                )
                                .Order(StringComparer.Ordinal),
                            new[] { firstDirection, secondDirection }.Order(StringComparer.Ordinal)
                        );
                    }
                );
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ThePlatinumNotesUseTheSameReserveNameAsTheReserveColumn()
    {
        var ring = new MiningRing { Reserve = "Pristine", Hotspots = { ["Platinum"] = 3 } };
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);
            string reserve = LocalizationCatalog.Translate(ring.Reserve);
            string notes = LocalizationCatalog.Translate(PlatinumSpotRowViewModel.Create(ring).Features);

            Assert.NotEqual(ring.Reserve, reserve);
            Assert.Equal(LocalizationCatalog.Translate("3 Platinum hotspots") + " · " + reserve, notes);
        }
    }

    [Theory]
    [InlineData(" | 3 trips in this ship", " | 3 Fahrten mit diesem Schiff")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void LabelsForALongerTextKeepTheirSpaces(string? label, string expected)
    {
        LocalizationCatalog.Initialize("de");

        Assert.Equal(expected, LocalizationCatalog.TranslateLabel(label));
    }

    /// <summary>A name or a note can equal an app label and must still be shown as it is.</summary>
    [Theory]
    [InlineData("Active")]
    [InlineData("Paused")]
    [InlineData("body")]
    [InlineData("on system")]
    [InlineData("Unknown")]
    [InlineData("No commander loaded")]
    public void ACommanderNamedLikeALabelIsNotTranslated(string commanderName)
    {
        string root = Directory.CreateTempSubdirectory("SrvSurvey-Names-").FullName;
        try
        {
            foreach (string language in TranslatedLanguages)
            {
                LocalizationCatalog.Initialize(language);
                var viewModel = new EdsmSettingsViewModel(new CommanderProfileStore(root));
                viewModel.SetCommanderProfile("F123", commanderName, isOdyssey: true, savedApiKey: "personal-key");

                Assert.Equal(
                    LocalizationCatalog
                        .FindExactTranslation("EDSM synchronization is enabled for {0}.")
                        ?.Replace("{0}", commanderName, StringComparison.Ordinal),
                    LocalizationCatalog.Translate(viewModel.CredentialStatus)
                );
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("Paused")]
    [InlineData("on system")]
    [InlineData("Loaded 3 saved routes.")]
    [InlineData("Look for 2 signals")]
    public void ACopiedNoteIsNotTranslated(string note)
    {
        foreach (string language in TranslatedLanguages)
        {
            LocalizationCatalog.Initialize(language);

            Assert.EndsWith(note, LocalizationCatalog.Translate($"Copied note: {note}"), StringComparison.Ordinal);
        }
    }

    /// <summary>A note is never read as another sentence, so a long one cannot nest without end.</summary>
    [Fact]
    public void ALongNoteWithRepeatedWordsIsShownAsItIs()
    {
        string note = string.Concat(Enumerable.Repeat("by ", 100_000)) + "me";
        LocalizationCatalog.Initialize("de");

        Assert.EndsWith(
            note,
            LocalizationCatalog.Translate($"Copied commander notes: {note}"),
            StringComparison.Ordinal
        );
    }

    /// <summary>Names, file names, and quoted text can equal a catalog entry and must still be shown as they are.</summary>
    [Theory]
    [InlineData("EDSM synchronization is enabled for {0}.", "Journal")]
    [InlineData("EDSM synchronization is enabled for {0}.", "journal")]
    [InlineData("EDSM synchronization is enabled for {0}.", "Lead")]
    [InlineData("Saved '{0}' with banner", "site ID")]
    [InlineData("Exported 2 route files to {0}.", "/home/route")]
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
