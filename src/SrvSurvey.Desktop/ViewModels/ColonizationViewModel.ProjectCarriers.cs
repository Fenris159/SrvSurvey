using System.Windows.Input;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Desktop.ViewModels;

public sealed partial class ColonizationViewModel
{
    private WorkspaceAsyncCommand? linkCarrierToProjectsCommand;
    private WorkspaceAsyncCommand? unlinkCarrierFromProjectsCommand;
    private int projectCarrierLifetime;
    private (string? Commander, string FrontierId, string Callsign)? carrierDock;
    private long dockedCarrierMarketId;
    private bool dockReviewPending;
    private bool deferCarrierWarning;
    internal bool EditingProjectLinks { get; set; }
    private string dockWarning = string.Empty;
    private string carrierLinkWarning = string.Empty;
    private HashSet<string> reviewedCarrierLinks = [];
    private readonly HashSet<string> promptedCarrierLinks = [];
    private CancellationTokenSource? carrierReview;
    internal NotificationViewModel? CarrierNotifications { get; init; }
    internal Func<bool>? CanShowCarrierReview { get; set; }
    internal Func<
        string,
        IReadOnlyList<ColonizationCarrierChoice>,
        CancellationToken,
        Task
    >? ShowCarrierReview { get; set; }
    internal bool CarrierJournalCurrent { get; set; } = true;
    public long DockedCarrierMarketId => dockedCarrierMarketId;

    public string CarrierLinkWarning
    {
        get => carrierLinkWarning;
        private set => SetField(ref carrierLinkWarning, value);
    }

    private IEnumerable<ColonizationProjectFleetCarrier> AffiliatedLinks() =>
        Projects.Where(row => row.CanOpenLinks).SelectMany(row => row.Project.LinkedFleetCarriers ?? []);

    private ColonizationFleetCarrier[] AffiliatedCarriers() =>
        LinkedFleetCarriers
            .Concat(
                AffiliatedLinks()
                    .Select(link => new ColonizationFleetCarrier
                    {
                        IsProjectOnly = true,
                        MarketId = link.MarketId,
                        Name = link.Name,
                        DisplayName = link.DisplayName,
                        LastRefresh = link.LastRefresh,
                    })
            )
            .Where(carrier => carrier.MarketId > 0)
            .GroupBy(carrier => carrier.MarketId)
            .Select(group =>
                group.First() with
                {
                    Name =
                        group.FirstOrDefault(item => item.IsProjectOnly && IsCallsign(item.Name?.Trim()))?.Name
                        ?? group.First().Name,
                    LastRefresh = group.Max(item => item.LastRefresh),
                }
            )
            .ToArray();

    internal static bool IsCallsign(string? value) =>
        value is { Length: 7 }
        && value[3] == '-'
        && value[..3].All(char.IsAsciiLetterOrDigit)
        && value[4..].All(char.IsAsciiLetterOrDigit);

    internal ColonizationCarrierChoice[] LinkOptions()
    {
        var choices = ColonizationCarrierChoice.CreateOptions(AffiliatedCarriers()).Skip(1).ToList();
        if (CurrentCarrierDock() is { } dock)
        {
            int index = choices.FindIndex(item => item.MarketId == dock.MarketId);
            if (index < 0)
            {
                choices.Add(new(dock.MarketId, dock.Callsign) { Callsign = dock.Callsign });
            }
            else if (choices[index].Callsign != dock.Callsign)
            {
                choices[index] = choices[index] with { Callsign = dock.Callsign, Label = dock.Callsign };
            }
        }
        return choices.ToArray();
    }

    private static IEnumerable<string> ReviewKeys(
        string buildId,
        ColonizationCarrierChoice choice,
        IEnumerable<ColonizationCarrierChoice> options
    ) =>
        options
            .Where(item => item.MarketId != choice.MarketId)
            .Select(item => $"{buildId}/{choice.Callsign}/{choice.MarketId}/{item.MarketId}");

    private void UpdateCarrierDock(IReadOnlyList<JournalEventEnvelope> entries, string? commander, string? frontierId)
    {
        if (
            frontierId is null
            || recovery.CurrentDock is not { MarketId: > 0 } dock
            || !string.Equals(dock.StationType, FleetCarrierStationType, StringComparison.OrdinalIgnoreCase)
        )
        {
            carrierDock = null;
            return;
        }
        JournalEventEnvelope? entry = entries.LastOrDefault(item =>
            item.EventName
                is "Docked"
                    or "Location"
                    or "CarrierJump"
                    or "Fileheader"
                    or "Commander"
                    or "LoadGame"
                    or "FSDJump"
            || item.EventName == "Music" && GetJournalString(item.Payload, "MusicTrack") == "MainMenu"
        );
        if (entry is not null)
        {
            if (entry.EventName == "Docked" && entries.Any(item => item.EventName == "Undocked"))
            {
                UpdateDockNotification(string.Empty);
            }
            string station = (GetJournalString(entry.Payload, "StationName") ?? dock.StationName).Trim();
            string callsign = station[(station.LastIndexOf(' ') + 1)..];
            carrierDock =
                entry.EventName is "Docked" or "Location" or "CarrierJump"
                && new ColonizationConstructionState().Apply(entry)
                && IsCallsign(callsign)
                    ? (commander, frontierId, callsign.ToUpperInvariant())
                    : null;
        }
        else if (
            carrierDock?.FrontierId != frontierId
            || !string.Equals(carrierDock?.Commander, commander, StringComparison.OrdinalIgnoreCase)
        )
        {
            carrierDock = null;
        }
    }

    private (long MarketId, string Callsign)? CurrentCarrierDock()
    {
        if (
            disposed
            || !IsEnabled
            || !CarrierJournalCurrent
            || CommanderName is null
            || carrierDock is not { } owner
            || !string.Equals(owner.Commander, CommanderName, StringComparison.OrdinalIgnoreCase)
            || owner.FrontierId != recovery.FrontierId
            || recovery.CurrentDock is not { } dock
            || recovery.CurrentSystemAddress is { } address && address != dock.SystemAddress
        )
        {
            return null;
        }
        return (dock.MarketId, owner.Callsign);
    }

    private void UpdateDockNotification(string message)
    {
        if (dockWarning == message)
        {
            return;
        }
        if (dockWarning.Length > 0)
        {
            CarrierNotifications?.UpdateMessage(dockWarning, message);
        }
        else if (message.Length > 0)
        {
            dockReviewPending = true;
            CarrierNotifications?.ShowMessage(message);
        }
        if (message.Length == 0)
        {
            dockReviewPending = false;
        }
        dockWarning = message;
    }

    private sealed record CarrierConflict(
        ColonizationCarrierChoice Carrier,
        string[] Keys,
        string Message,
        bool Mismatch
    );

    private IEnumerable<CarrierConflict> CarrierConflicts(
        ColonizationProjectRowViewModel row,
        Dictionary<long, ColonizationCarrierChoice> byMarketId,
        ILookup<string, ColonizationCarrierChoice> byCallsign,
        (long MarketId, string Callsign)? dock
    )
    {
        foreach (long linkedId in (row.Project.LinkedFleetCarriers ?? []).Select(link => link.MarketId))
        {
            if (!byMarketId.TryGetValue(linkedId, out ColonizationCarrierChoice? choice))
            {
                continue;
            }
            string callsign = choice.Callsign;
            bool mismatch = dock?.Callsign == callsign && dock.Value.MarketId != linkedId;
            IEnumerable<ColonizationCarrierChoice> matches = byCallsign[callsign];
            if (!mismatch && ReviewKeys(row.Project.BuildId, choice, matches).All(reviewedCarrierLinks.Contains))
            {
                continue;
            }
            string linked = $"{row.BuildName} · {callsign} · Linked MarketID {linkedId}";
            string message = mismatch
                ? $"{linked} · Docked MarketID {DockedCarrierMarketId}. Sales may go unreported."
                : linked;
            long[] others = matches
                .Where(item => item != choice && (!mismatch || item.MarketId != DockedCarrierMarketId))
                .Select(item => item.MarketId)
                .Order()
                .ToArray();
            if (others.Length > 0)
            {
                message = $"{message} · Other IDs: {string.Join(", ", others)}";
            }
            string[] promptKeys = matches.Select(item => $"{row.Project.BuildId}/{callsign}/{item.MarketId}").ToArray();
            yield return new CarrierConflict(choice, promptKeys, message, mismatch);
        }
    }

    internal void UpdateCarrierLinkWarning(bool profileChanged = false)
    {
        if (deferCarrierWarning)
        {
            return;
        }
        (long MarketId, string Callsign)? dock = CurrentCarrierDock();
        if (dockedCarrierMarketId != (dock?.MarketId ?? 0))
        {
            UpdateDockNotification(string.Empty);
        }
        SetField(ref dockedCarrierMarketId, dock?.MarketId ?? 0, nameof(DockedCarrierMarketId));
        var byMarketId = LinkOptions().Where(item => IsCallsign(item.Callsign)).ToDictionary(item => item.MarketId);
        ILookup<string, ColonizationCarrierChoice> byCallsign = byMarketId.Values.ToLookup(item => item.Callsign);
        var conflicts = new List<CarrierConflict>();
        foreach (ColonizationProjectRowViewModel row in Projects)
        {
            int before = conflicts.Count;
            if (!disposed && IsEnabled && hasCurrentShoppingProjects && row.CanOpenLinks)
            {
                conflicts.AddRange(CarrierConflicts(row, byMarketId, byCallsign, dock));
            }
            row.SetCarrierWarning(before != conflicts.Count);
        }
        CarrierConflict[] ordered = conflicts
            .OrderByDescending(item => item.Mismatch)
            .ThenBy(item => item.Message, StringComparer.Ordinal)
            .ToArray();
        UpdateDockNotification(
            string.Join(Environment.NewLine, ordered.Where(item => item.Mismatch).Select(item => item.Message))
        );
        string warning = string.Join(Environment.NewLine, ordered.Select(item => item.Message));
        if (CarrierLinkWarning != warning || profileChanged || dockReviewPending)
        {
            carrierReview?.Cancel();
            CarrierLinkWarning = warning;
        }
        string[] keys = ordered.SelectMany(item => item.Keys).ToArray();
        if (
            keys.Length > 0
            && !IsBusy
            && !EditingProjectLinks
            && ShowCarrierReview is { } show
            && CanShowCarrierReview?.Invoke() != false
            && (dockReviewPending || !keys.All(promptedCarrierLinks.Contains))
        )
        {
            promptedCarrierLinks.UnionWith(keys);
            dockReviewPending = false;
            _ = ReviewCarrierLinksAsync(
                show,
                ordered.Select(item => item.Carrier).DistinctBy(item => item.MarketId).ToArray()
            );
        }
    }

    private async Task ReviewCarrierLinksAsync(
        Func<string, IReadOnlyList<ColonizationCarrierChoice>, CancellationToken, Task> show,
        ColonizationCarrierChoice[] choices
    )
    {
        using var review = new CancellationTokenSource();
        carrierReview = review;
        try
        {
            await show(CarrierLinkWarning, choices, review.Token);
        }
        catch (OperationCanceledException) when (review.IsCancellationRequested)
        {
            // The dock or project changed while waiting for the main window.
        }
        finally
        {
            if (carrierReview == review)
            {
                carrierReview = null;
            }
        }
    }

    internal void ShowCarrierProjects(long marketId)
    {
        SelectedWorkspaceTabIndex = 0;
        ProjectSystemFilter = AllProjectSystems;
        ProjectBuildFilter = AllProjectBuilds;
        ProjectCarrierFilter =
            ProjectCarrierOptions.FirstOrDefault(choice => choice.MarketId == marketId) ?? AllProjectCarriers;
    }

    public ICommand LinkCarrierToSelectedProjectsCommand =>
        linkCarrierToProjectsCommand ??= new WorkspaceAsyncCommand(
            LinkCarrierToSelectedProjectsAsync,
            CanChangeSelectedProjectCarriers,
            preventReentrancy: false
        );

    public ICommand UnlinkCarrierFromSelectedProjectsCommand =>
        unlinkCarrierFromProjectsCommand ??= new WorkspaceAsyncCommand(
            UnlinkCarrierFromSelectedProjectsAsync,
            CanChangeSelectedProjectCarriers,
            preventReentrancy: false
        );

    public bool ShowProjectCarrierActions =>
        projectBuildFilter.Value is ColonizationProjectBuildFilter.Building or ColonizationProjectBuildFilter.Loading;

    public Task LinkCarrierToSelectedProjectsAsync() => ChangeSelectedProjectCarriersAsync(link: true);

    public Task UnlinkCarrierFromSelectedProjectsAsync() => ChangeSelectedProjectCarriersAsync(link: false);

    /// <summary>Requires an enabled commander, Building or Loading filter, checked carriers and a shown eligible project.</summary>
    private bool CanChangeSelectedProjectCarriers() =>
        !disposed
        && IsEnabled
        && !IsBusy
        && CommanderName is not null
        && ShowProjectCarrierActions
        && client is IRavenColonialProjectCarrierClient
        && CarrierSelection.SelectedCount > 0
        && VisibleProjects.Any(row => row.IsShown && CanBulkEditCarrierLinks(row.Project));

    private bool CanBulkEditCarrierLinks(ColonizationProject project) =>
        project.IsProtected is null
        && project.Commanders is { Count: 0 }
        && string.IsNullOrWhiteSpace(project.ArchitectName)
            ? projectScope.IsAffiliated(project) && ColonizationProjectCarrierLinks.CanLink(project)
            : CanEditLinks(project) && HasStoredRavenApiKey;

    private async Task<ColonizationCommanderProjects> LoadBulkLinkAccessAsync(string commander)
    {
        if (recovery.ApiKey is { } key && !await LinkSignerMatchesAsync(key))
        {
            throw new InvalidDataException("The Raven key does not match the active commander.");
        }
        return await client.GetCommanderProjectsAsync(commander, CancellationToken.None);
    }

    /// <summary>Captures the visible Show selection and carrier once, continuing past individual Raven failures.</summary>
    private async Task ChangeSelectedProjectCarriersAsync(bool link)
    {
        if (!CanChangeSelectedProjectCarriers() || client is not IRavenColonialProjectCarrierClient carrierClient)
        {
            return;
        }

        int version = recovery.ProfileVersion;
        int lifetime = projectCarrierLifetime;
        bool IsCurrentOperation() => lifetime == projectCarrierLifetime && IsCurrentProjectProfile(version);
        IReadOnlyList<ColonizationFleetCarrier> carriers = CarrierSelection.ResolveCarriers();
        ColonizationProject[] selected = VisibleProjects
            .Where(row => row.IsShown)
            .Select(row => row.Project)
            .DistinctBy(project => project.BuildId, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        int updated = 0;
        var failures = new List<string>();
        IsBusy = true;
        PauseCurrentSystemPlanning();
        StatusMessage = link
            ? "Linking carrier to selected projects..."
            : "Unlinking carrier from selected projects...";
        try
        {
            ColonizationCommanderProjects current = await LoadBulkLinkAccessAsync(CommanderName!);
            foreach (
                (ColonizationProject project, ColonizationFleetCarrier carrier) in selected.SelectMany(project =>
                    carriers.Select(carrier => (project, carrier))
                )
            )
            {
                if (!IsCurrentOperation())
                {
                    return;
                }
                if (
                    await TryChangeProjectCarrierAsync(
                        carrierClient,
                        current.Projects,
                        project,
                        carrier,
                        link,
                        IsCurrentOperation,
                        failures
                    )
                )
                {
                    updated++;
                }
            }
            if (IsCurrentOperation())
            {
                StatusMessage = link
                    ? $"Carrier links added: {updated:N0}. Failed: {failures.Count:N0}."
                    : $"Carrier links removed: {updated:N0}. Failed: {failures.Count:N0}.";
                if (failures.Count > 0)
                {
                    StatusMessage += " " + string.Join("; ", failures);
                }
            }
        }
        catch (Exception exception)
            when (exception is HttpRequestException or InvalidDataException or TaskCanceledException)
        {
            if (IsCurrentOperation())
            {
                StatusMessage = LinkFailure(exception);
            }
        }
        finally
        {
            IsBusy = false;
            await RefreshPendingAsync(CancellationToken.None);
        }
    }

    /// <summary>Changes one eligible association, applies acknowledgements only to its owning operation and retains failures.</summary>
    private async Task<bool> TryChangeProjectCarrierAsync(
        IRavenColonialProjectCarrierClient carrierClient,
        IReadOnlyList<ColonizationProject> activeProjects,
        ColonizationProject project,
        ColonizationFleetCarrier carrier,
        bool link,
        Func<bool> isCurrent,
        List<string> failures
    )
    {
        // Plans use synthetic build IDs and must never reach the project API, even in a mixed selection.
        if (!ColonizationProjectCarrierLinks.CanLink(project))
        {
            return false;
        }
        ColonizationProject? fresh = activeProjects.FirstOrDefault(item =>
            item.BuildId == project.BuildId && item.SystemAddress == project.SystemAddress
        );
        if (
            project.LinkedFleetCarriers is null
            || fresh?.LinkedFleetCarriers is null
            || !CanBulkEditCarrierLinks(project)
            || !CanBulkEditCarrierLinks(fresh)
        )
        {
            failures.Add(project.BuildName + " · " + LinkAccessChanged);
            return false;
        }
        if (
            !link
            && carrier.IsProjectOnly
            && fresh.LinkedFleetCarriers.Any(item =>
                item.MarketId == carrier.MarketId && item.AssignedCommodities is not { Count: 0 }
            )
        )
        {
            failures.Add($"{project.BuildName} / {carrier.Name} · Clear commodity assignments before unlinking.");
            return false;
        }
        try
        {
            if (link)
            {
                await carrierClient.LinkProjectCarrierAsync(project.BuildId, carrier.MarketId, CancellationToken.None);
            }
            else
            {
                await carrierClient.UnlinkProjectCarrierAsync(
                    project.BuildId,
                    carrier.MarketId,
                    CancellationToken.None
                );
            }
            if (!isCurrent())
            {
                return false;
            }
            ApplyProjectCarrierLinks(
                project.BuildId,
                current => ColonizationProjectCarrierLinks.Apply(current, carrier, link)
            );
            return true;
        }
        catch (Exception exception)
            when (exception is HttpRequestException or InvalidDataException or TaskCanceledException)
        {
            failures.Add($"{project.BuildName} / {carrier.Name}: {LinkFailure(exception)}");
            return false;
        }
    }

    /// <summary>Reflects acknowledged links without reloading saved Show flags or replacing newer project data.</summary>
    private void ApplyProjectCarrierLinks(string buildId, Func<ColonizationProject, ColonizationProject> update)
    {
        ColonizationProject? current = recovery.Projects.FirstOrDefault(project =>
            string.Equals(project.BuildId, buildId, StringComparison.OrdinalIgnoreCase)
        );
        if (current is null)
        {
            return;
        }
        ColonizationProject updated = update(current);
        recovery.ReplaceWorkspace(
            recovery.Projects.Select(project => project == current ? updated : project),
            recovery.FleetCarriers
        );
        RebuildProjectRows();
        UpdateProjectSummary();
    }

    private void RaiseProjectCarrierCommandStates()
    {
        OnPropertyChanged(nameof(ShowProjectCarrierActions));
        linkCarrierToProjectsCommand?.Refresh();
        unlinkCarrierFromProjectsCommand?.Refresh();
    }
}
