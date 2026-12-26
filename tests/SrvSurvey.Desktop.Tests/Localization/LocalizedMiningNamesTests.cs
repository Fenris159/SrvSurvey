using System.Globalization;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Journal;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Presentation;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.Localization;

[Collection(LocalizationTestCollection.Name)]
public sealed class LocalizedMiningNamesTests : IDisposable
{
    [Theory]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("pt-BR")]
    [InlineData("ru")]
    [InlineData("zh-Hans")]
    public void EveryManifestCommodityHasACatalogEntry(string language)
    {
        LocalizationCatalog.Initialize(language);

        Assert.DoesNotContain(
            ColonizationManifestCommodity.All,
            commodity => LocalizationCatalog.FindExactTranslation(commodity.Name) is null
        );
    }

    [Fact]
    public void EveryManifestCommodityIsWrittenInChinese()
    {
        LocalizationCatalog.Initialize("zh-Hans");

        Assert.DoesNotContain(
            ColonizationManifestCommodity.All,
            commodity => LocalizationCatalog.FindExactTranslation(commodity.Name) == commodity.Name
        );
    }

    [Theory]
    [InlineData("fr", "ancientorb", "Guardian Orb", "Orbe Antique")]
    [InlineData("fr", "airelics", "AI Relics", "Reliquats d'IA")]
    [InlineData("zh-Hans", "beer", "Beer", "啤酒")]
    [InlineData("zh-Hans", "basicmedicines", "Basic Medicines", "基础药品")]
    [InlineData("de", "gold", "Gold", "Gold")]
    [InlineData("de", "unlistedcargo", "Unlisted cargo", "Unlisted cargo")]
    public void CargoUsesTheCatalogNameBeforeTheJournalLabel(
        string language,
        string name,
        string journalLabel,
        string expected
    )
    {
        LocalizationCatalog.Initialize(language);
        var cargo = new CargoItem(name, journalLabel, 1, 0);

        Assert.Equal(expected, MiningItemNameConverter.FormatCargoName(cargo, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("arg")]
    [InlineData("argent")]
    [InlineData("silver")]
    public void MineralPickerAcceptsTheTranslatedLabelAndKeepsTheEnglishValue(string query)
    {
        LocalizationCatalog.Initialize("fr");
        var chips = new MiningChipBoxViewModel("Mineral / metal", ["Any", "Gold", "Silver"], "Any", ["Any"])
        {
            Query = query,
        };

        Assert.Equal(["Silver"], chips.Suggestions);
        chips.AddQuery();

        Assert.Equal(["Silver"], chips.Selected);
    }

    [Fact]
    public void MineralPickerPrefersTheWholeTranslatedLabelOverPartialMatches()
    {
        LocalizationCatalog.Initialize("fr");
        var chips = new MiningChipBoxViewModel("Mineral / metal", ["Any", "Coral Sap", "Gold"], "Any", ["Any"])
        {
            Query = "or",
        };

        Assert.True(chips.Suggestions.Count > 1);
        chips.AddQuery();

        Assert.Equal(["Gold"], chips.Selected);
    }

    [Theory]
    [InlineData("PLA", "Platinum")]
    [InlineData("pla", "Platinum")]
    [InlineData("Plata", "Silver")]
    public void MineralPickerAcceptsTheShortLabelOnTheChip(string query, string expected)
    {
        LocalizationCatalog.Initialize("es");
        var chips = new MiningChipBoxViewModel("Mineral / metal", ["Any", "Silver", "Platinum"], "Any", ["Any"])
        {
            Query = query,
        };
        Assert.Equal("PLA", chips.ChipLabel("Platinum"));

        chips.AddQuery();

        Assert.Equal([expected], chips.Selected);
    }

    [Theory]
    [InlineData("PLA", "Platinum")]
    [InlineData("gld", "Gold")]
    public void SingleMineralPickersAcceptCodesWhileShowingFullNames(string query, string expected)
    {
        LocalizationCatalog.Initialize("es");
        var chips = new MiningChipBoxViewModel(
            "Ring mineral",
            ["Any", "Gold", "Silver", "Platinum"],
            "Platinum",
            options: new(MaximumSelections: 1, ShowFullNames: true)
        )
        {
            Query = query,
        };

        chips.AddQuery();

        Assert.Equal([expected], chips.Selected);
        Assert.Equal(expected, Assert.Single(chips.Tags).Label);
    }

    [Theory]
    [InlineData("Station types")]
    [InlineData("Commodity category")]
    public void PickersWithoutCommoditiesHaveNoCodes(string title)
    {
        var chips = new MiningChipBoxViewModel(
            title,
            ["Orbis", "Gold"],
            "",
            options: new(ShowFullNames: true, AllowEmpty: true)
        )
        {
            Query = "ORB",
        };
        Assert.Equal(["Orbis"], chips.Suggestions);

        // A mineral picker finds Gold by this code.
        chips.Query = "GLD";
        Assert.Empty(chips.Suggestions);
        chips.AddQuery();
        Assert.Empty(chips.Selected);
        Assert.Equal("Gold", chips.ChipLabel("Gold"));
    }

    [Fact]
    public void MineralPickerDoesNotGuessBetweenChoicesWithTheSameShortLabel()
    {
        var chips = new MiningChipBoxViewModel("Mineral / metal", ["Any", "Platinum", "platinum "], "Any", ["Any"])
        {
            Query = "PLA",
        };
        Assert.Equal(chips.ChipLabel("Platinum"), chips.ChipLabel("platinum "));

        chips.AddQuery();

        Assert.Equal(["Any"], chips.Selected);
    }

    [Theory]
    [InlineData("raccourcis")]
    [InlineData("hotkey")]
    [InlineData("Keyboard shortcuts")]
    public void SettingsSearchFindsTranslatedTitlesAndEnglishWords(string query)
    {
        LocalizationCatalog.Initialize("fr");
        var settings = new SettingsWorkspaceViewModel { SearchQuery = query };

        Assert.Contains(
            settings.GroupedSearchResults.SelectMany(group => group.Results),
            result => result.Title == "Keyboard shortcuts"
        );
    }

    public void Dispose()
    {
        LocalizationCatalog.Initialize("en");
    }
}
