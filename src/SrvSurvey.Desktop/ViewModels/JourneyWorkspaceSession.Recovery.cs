using System.Windows.Input;
using SrvSurvey.Core.Journeys;

namespace SrvSurvey.Desktop.ViewModels;

internal sealed partial class JourneyWorkspaceSession
{
    private WorkspaceAsyncCommand? clearUnavailableJourneyCommand;
    private WorkspaceAsyncCommand? resumeJourneyCommand;
    private JourneyRecoveryReference? recoveryReference;

    public bool HasUnavailableJourney => recoveryReference is not null;

    public ICommand ClearUnavailableJourneyCommand =>
        clearUnavailableJourneyCommand ??= new WorkspaceAsyncCommand(
            ClearUnavailableJourneyAsync,
            () => HasUnavailableJourney && !IsBusy && !IsDirty,
            preventReentrancy: false
        );

    public bool CanResumeJourney => selectedDocument is { IsActive: true } && !HasActiveJourney && !IsBusy && !IsDirty;

    public ICommand ResumeJourneyCommand =>
        resumeJourneyCommand ??= new WorkspaceAsyncCommand(
            ResumeJourneyAsync,
            () => CanResumeJourney,
            preventReentrancy: false
        );

    public async Task ResumeJourneyAsync()
    {
        if (!CanResumeJourney || selectedDocument is not { } selected || frontierId is null)
        {
            return;
        }
        using BusyScope busy = BeginBusy();
        try
        {
            JourneyServiceResult result = await StartAttachedAsync(() =>
                journeyService.ResumeAsync(frontierId, isOdyssey, selected.FileName)
            );
            await RefreshCatalogAsync(result.Journey?.FileName);
            CaptureRecoveryReference(result.Recovery);
            SetInitializationStatus(result);
            RaiseActiveState();
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            StatusMessage = "The saved journey could not be resumed: " + exception.Message;
        }
    }

    private void CaptureRecoveryReference(JourneyRecoveryReference? reference)
    {
        recoveryReference =
            reference is not null
            && string.Equals(reference.FrontierId, frontierId, StringComparison.OrdinalIgnoreCase)
            && reference.IsOdyssey == isOdyssey
                ? reference
                : null;
        OnPropertyChanged(nameof(HasUnavailableJourney));
        clearUnavailableJourneyCommand?.Refresh();
        resumeJourneyCommand?.Refresh();
        OnPropertyChanged(nameof(CanResumeJourney));
    }

    public async Task ClearUnavailableJourneyAsync()
    {
        if (recoveryReference is not { } reference || IsBusy || IsDirty)
        {
            return;
        }
        using BusyScope busy = BeginBusy();
        try
        {
            bool cleared = await journeyService.ClearUnavailableJourneyAsync(reference);
            await RefreshAsync();
            string message = cleared
                ? "The unavailable journey's active selection was cleared. Its saved file was kept. You can begin a new journey."
                : "The active selection changed or its saved journey is readable again. Nothing was cleared.";
            StartStatus = message;
            if (catalogErrors.Count == 0)
            {
                StatusMessage = message;
            }
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            StartStatus = "The active journey selection could not be cleared: " + exception.Message;
            StatusMessage = StartStatus;
        }
    }
}
