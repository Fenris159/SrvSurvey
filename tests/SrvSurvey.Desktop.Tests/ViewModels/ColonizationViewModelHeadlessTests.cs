using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Desktop.Tests.Infrastructure;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.ViewModels;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class ColonizationViewModelHeadlessTests : IDisposable
{
    private readonly ColonizationViewModelTests colonization = new();
    private readonly ColonizationWorkflowSimulationTests workflow = new();

    [AvaloniaFact]
    public async Task SavingRavenKeyKeepsCommandStateOnTheUiThread()
    {
        var validation = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new ColonizationViewModelTests.StubRavenColonialClient { ApiKeyValidation = validation };
        using ColonizationViewModel viewModel = colonization.Create(client);
        viewModel.SetCommanderProfile("F123", isOdyssey: true, apiKey: null);
        await viewModel.SetCommanderAsync("Test Cmdr");
        viewModel.RavenApiKey = "secret-key";
        var button = new Button { Command = viewModel.SaveRavenApiKeyCommand };
        var window = new Window { Content = button };
        window.Show();

        try
        {
            Task save = viewModel.SaveRavenApiKeyAsync();
            Assert.True(viewModel.IsFleetCarrierSyncBusy);

            await Task.Run(() => validation.SetResult("Test Cmdr"));
            await save;

            Assert.False(viewModel.IsFleetCarrierSyncBusy);
            Assert.Equal("secret-key", viewModel.RavenApiKey);
        }
        finally
        {
            window.Close();
        }

        GC.KeepAlive(button);
    }

    [AvaloniaFact]
    public async Task CommanderSwitchDuringAutomaticLoadStillFetchesTheNewCommander()
    {
        var clock = new ColonizationViewModelTests.AutoRefreshClock();
        ColonizationViewModelTests.StubRavenColonialClient client = ColonizationViewModelTests.ShoppingClient(300);
        using ColonizationViewModel model = colonization.Create(client, clock.DelayAsync);
        model.IsEnabled = true;
        await model.SetCommanderAsync("Test Cmdr");
        var started = new TaskCompletionSource();
        client.LoadWorkspace = commander =>
        {
            if (commander == "Other Cmdr")
            {
                return Task.FromResult(ColonizationViewModelTests.ShoppingWorkspace(50));
            }
            started.TrySetResult();
            return new TaskCompletionSource<ColonizationCommanderProjects>().Task;
        };
        model.IsAutoRefreshEnabled = true;
        (await clock.NextTickAsync()).SetResult();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await model.SetCommanderAsync("Other Cmdr");
        await model.AutoRefreshTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(model.IsAutoRefreshEnabled);
        Assert.False(model.IsBusy);
        Assert.Equal("Other Cmdr", model.CommanderName);
        Assert.Equal(3, client.LoadCount);
        Assert.Equal(50, Assert.Single(model.Projects).Project.Commodities["steel"]);
    }

    [AvaloniaFact]
    public async Task ConfirmingADockedProjectLeavesTheWindowAbleToAcceptAnotherClick()
    {
        var client = new ColonizationWorkflowSimulationTests.WorkflowClient { Architect = "Test Cmdr" };
        using ColonizationViewModel viewModel = await workflow.ReadyAsync(client);
        ColonizationProjectEditorViewModel editor = viewModel.ProjectEditor;
        await editor.PrepareAsync();
        editor.SelectedBuild = editor.BuildOptions.Single(option => option.Build.BuildType == "no_truss");
        editor.SelectedLayout = "no_truss";
        if (string.IsNullOrWhiteSpace(editor.BodyName))
        {
            editor.BodyName = "Peralta 4 a";
        }

        await editor.ReviewAsync();

        int otherClicks = 0;
        var confirm = new Button
        {
            Content = "Confirm publish",
            Command = editor.ConfirmCommand,
            Width = 160,
            Height = 36,
        };
        var other = new Button
        {
            Content = "Still here",
            Width = 160,
            Height = 36,
        };
        other.Click += (_, _) => otherClicks++;
        var window = new Window
        {
            Width = 400,
            Height = 220,
            Content = new StackPanel
            {
                Spacing = 12,
                Margin = new Thickness(20),
                Children = { confirm, other },
            },
        };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            Point confirmClick = confirm.TranslatePoint(new Point(20, 12), window)!.Value;
            window.MouseDown(confirmClick, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(confirmClick, MouseButton.Left, RawInputModifiers.None);
            HeadlessLayout.Flush(window);

            Point otherClick = other.TranslatePoint(new Point(20, 12), window)!.Value;
            window.MouseDown(otherClick, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(otherClick, MouseButton.Left, RawInputModifiers.None);

            Assert.Equal(1, otherClicks);
            Assert.True(editor.HasCreatedProject);
        }
        finally
        {
            window.Close();
        }
    }

    public void Dispose()
    {
        colonization.Dispose();
        workflow.Dispose();
    }
}
