using SrvSurvey.Core.Frontier;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Platform.Frontier;
using SrvSurvey.Desktop.Tests.Localization;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

[Collection(LocalizationTestCollection.Name)]
public sealed class LocalizationViewModelTests : IDisposable
{
    private readonly string temporaryDirectory = Path.Combine(
        Path.GetTempPath(),
        $"SrvSurvey-localization-view-model-tests-{Guid.NewGuid():N}"
    );

    [Fact]
    public async Task SelectingLanguagePersistsAndUsesControlledRestart()
    {
        LocalizationCatalog.Initialize("en");
        string settingsPath = Path.Combine(temporaryDirectory, "ui-settings.json");
        var store = new LocalizationSettingsStore(settingsPath, Path.Combine(temporaryDirectory, "profile"));
        var viewModel = new LocalizationViewModel(store);
        bool restarted = false;
        viewModel.SetRestartHandler(() =>
        {
            restarted = true;
            return Task.CompletedTask;
        });

        viewModel.SelectedLanguage = viewModel.Languages.Single(language => language.Code == "es");

        Assert.True(viewModel.IsRestartRequired);
        Assert.True(viewModel.RestartCommand.CanExecute(null));
        Assert.Contains("Restart SrvSurvey", viewModel.StatusMessage);
        Assert.Equal("es", store.Load());

        viewModel.RestartCommand.Execute(null);
        await WaitUntilAsync(() => restarted);

        Assert.True(restarted);
    }

    /// <summary>Verifies that numeric rank, merits, and timestamped journal-source text use complete translation formats.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PowerplayRankAndTimestampedSourceAreFullyTranslatable(bool fromLocal)
    {
        LocalizationCatalog.Initialize("de");
        FrontierAccountSnapshot snapshot = CommanderProfileViewModelTests.CreateSnapshot(DateTimeOffset.UnixEpoch) with
        {
            Ranks = [],
            Powerplay = new("Aisling Duval", 160, 500, DateTimeOffset.UnixEpoch),
        };
        using var model = new CommanderProfileViewModel(
            new CommanderProfileViewModelTests.StubAccountService(
                new FrontierAccountState(true, snapshot, snapshot.FetchedAt)
            )
        );
        await model.SetCommanderContextAsync("F123", "Fenris", refreshIfOpen: true);
        if (fromLocal)
        {
            model.UpdateJournalPowerplay(
                "F123",
                [
                    CommanderProfileViewModelTests.ParseJournalEvent(
                        """{"timestamp":"2026-10-23T03:00:00Z","event":"PowerplayRank","Power":"Aisling Duval","Rank":161}"""
                    ),
                ]
            );
        }
        FrontierRankCardViewModel card = Assert.Single(model.Ranks);
        string translatedSource = LocalizationCatalog.Translate(card.Source);

        Assert.NotEqual(card.Source, translatedSource);
        Assert.EndsWith(card.Source.Split(" · ", 2)[1], translatedSource);
        Assert.NotEqual(card.RankText, LocalizationCatalog.Translate(card.RankText));
        Assert.NotEqual(card.MeritsText, LocalizationCatalog.Translate(card.MeritsText));
    }

    public void Dispose()
    {
        LocalizationCatalog.Initialize("en");
        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(temporaryDirectory, true);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        DateTime timeout = DateTime.UtcNow.AddSeconds(2);
        while (!predicate() && DateTime.UtcNow < timeout)
        {
            await Task.Delay(10);
        }
    }
}
