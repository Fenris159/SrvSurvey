using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Core.Journal;
using SrvSurvey.Desktop.Configuration;

namespace SrvSurvey.Desktop.ViewModels;

public sealed partial class ColonizationSystemEditorViewModel : INotifyPropertyChanged, IDisposable
{
    private const int MaximumBufferedJournalEvents = 2048;
    private int contextVersion;
    private int sessionVersion;
    private IReadOnlyList<ColonizationSystemSite>? pendingEditedSites;

    private readonly IRavenColonialClient client;
    private readonly AsyncCommand loadCommand;
    private readonly DelegateCommand requestBodyImportCommand;
    private readonly AsyncCommand confirmBodyImportCommand;
    private readonly DelegateCommand cancelBodyImportCommand;
    private readonly DelegateCommand addSiteCommand;
    private readonly DelegateCommand removeSiteCommand;
    private readonly AsyncCommand reviewCommand;
    private readonly AsyncCommand confirmPublishCommand;
    private readonly DelegateCommand cancelPublishCommand;
    private readonly ColonizationBuildCatalog buildCatalog;
    private readonly IReadOnlyList<ColonizationSiteBuildTypeChoice> catalogBuildTypes;
    private readonly Queue<JournalEventEnvelope> bufferedJournalEvents = [];
    private ColonizationSystemEditorContext context = ColonizationSystemEditorContext.Unavailable;
    private ColonizationSystemRecord? system;
    private List<ColonizationSystemSite> baseline = [];
    private List<ColonizationSystemSite> withheldSites = [];
    private ColonizationSystemSiteJournalTracker? journalTracker;
    private EliteStatus? latestStatus;
    private ColonizationSystemSiteReconciliationPlan? pendingPlan;
    private string? pendingContextIdentity;
    private ColonizationSystemSiteRowViewModel? selectedSite;
    private string newSiteName = string.Empty;
    private bool isBusy;
    private bool canEdit;
    private bool hasLocalChanges;
    private bool isBodyImportConfirmationPending;
    private bool captureUnknownSurfaceSites;
    private string statusMessage = "Choose a system to review its Raven Colonial sites.";
    private string reviewSummary = string.Empty;
    private IReadOnlyList<ColonizationSystemSiteConflict> conflicts = [];
    private IReadOnlyList<ColonizationSystemBodyOptionViewModel> bodies = [];

    public ColonizationSystemEditorViewModel(
        IRavenColonialClient client,
        ColonizationBuildCatalog buildCatalog,
        ColonizationSettingsStore? settingsStore = null,
        Func<DateTimeOffset>? utcNow = null
    )
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        this.buildCatalog = buildCatalog ?? throw new ArgumentNullException(nameof(buildCatalog));
        catalogStore = settingsStore;
        catalogUtcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        refreshSystemsCommand = new AsyncCommand(RefreshSystemsAsync, () => CanRefreshSystems);
        useCurrentSystemCommand = new DelegateCommand(UseCurrentSystem, () => CanUseCurrentSystem);
        catalogBuildTypes = ColonizationSiteBuildTypeChoice.FromCatalog(this.buildCatalog);
        loadCommand = new AsyncCommand(LoadAsync, () => CanLoad);
        rediscoverBodiesCommand = new AsyncCommand(RediscoverBodiesAsync, () => CanRediscoverBodies);
        updateScannedBodiesCommand = new AsyncCommand(UploadScannedBodiesAsync, () => CanUpdateBodyCatalog);
        requestBodyImportCommand = new DelegateCommand(
            RequestBodyImport,
            () => NeedsBodyImport && !HasLocalChanges && !IsBusy
        );
        confirmBodyImportCommand = new AsyncCommand(
            ConfirmBodyImportAsync,
            () => IsBodyImportConfirmationPending && !IsBusy
        );
        cancelBodyImportCommand = new DelegateCommand(
            CancelBodyImport,
            () => IsBodyImportConfirmationPending && !IsBusy
        );
        addSiteCommand = new DelegateCommand(AddSite, () => CanAddSite);
        removeSiteCommand = new DelegateCommand(
            RemoveSelectedSite,
            () => CanEdit && SelectedSite is not null && !IsBusy
        );
        reviewCommand = new AsyncCommand(ReviewAsync, () => CanReview);
        confirmPublishCommand = new AsyncCommand(ConfirmPublishAsync, () => CanConfirmPublish);
        cancelPublishCommand = new DelegateCommand(CancelPublish, () => IsPublishConfirmationPending && !IsBusy);
        LoadCommand = loadCommand;
        RequestBodyImportCommand = requestBodyImportCommand;
        ConfirmBodyImportCommand = confirmBodyImportCommand;
        CancelBodyImportCommand = cancelBodyImportCommand;
        AddSiteCommand = addSiteCommand;
        RemoveSiteCommand = removeSiteCommand;
        ReviewCommand = reviewCommand;
        ConfirmPublishCommand = confirmPublishCommand;
        CancelPublishCommand = cancelPublishCommand;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal event Action<string, ColonizationSystemRecord>? SystemPublished;

    public ICommand LoadCommand { get; }

    public ICommand RequestBodyImportCommand { get; }

    public ICommand ConfirmBodyImportCommand { get; }

    public ICommand CancelBodyImportCommand { get; }

    public ICommand AddSiteCommand { get; }

    public ICommand RemoveSiteCommand { get; }

    public ICommand ReviewCommand { get; }

    public ICommand ConfirmPublishCommand { get; }

    public ICommand CancelPublishCommand { get; }

    public ObservableCollection<ColonizationSystemSiteRowViewModel> Sites { get; } = [];

    public IReadOnlyList<ColonizationSystemSiteStatus> SiteStatuses { get; } =
        Enum.GetValues<ColonizationSystemSiteStatus>();

    public IReadOnlyList<ColonizationSystemBodyOptionViewModel> Bodies => bodies;

    public bool CanLoad =>
        !IsBusy
        && context.IsExternalDataEnabled
        && !string.IsNullOrWhiteSpace(context.CommanderName)
        && (!string.IsNullOrWhiteSpace(context.SystemName) || context.SystemAddress is > 0);

    public bool IsLoaded => system is not null;

    public long? LoadedSystemAddress => system?.SystemAddress;

    internal ColonizationSystemRecord? PlanningSnapshot =>
        system is null ? null : system with { Sites = SnapshotVisibleSites() };

    internal ColonizationSystemRecord? AuthoritativePlanningSnapshot => system;

    internal bool IsReplacingSites { get; private set; }

    public string SystemTitle =>
        system is null ? context.SystemName ?? "No live system" : $"{system.Name} ({system.SystemAddress})";

    public string Architect => string.IsNullOrWhiteSpace(system?.Architect) ? "Unassigned" : system.Architect;

    public bool IsOpenSystem => system?.IsOpen == true;

    public bool CanEdit
    {
        get => canEdit;
        private set
        {
            if (SetField(ref canEdit, value))
            {
                OnPropertyChanged(nameof(CanAddSite));
                OnPropertyChanged(nameof(CanReview));
                RaiseCommandStates();
            }
        }
    }

    public bool NeedsBodyImport => system is not null && system.Bodies is null;

    public bool IsBodyImportConfirmationPending
    {
        get => isBodyImportConfirmationPending;
        private set
        {
            if (SetField(ref isBodyImportConfirmationPending, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (SetField(ref isBusy, value))
            {
                OnPropertyChanged(nameof(CanLoad));
                OnPropertyChanged(nameof(CanAddSite));
                OnPropertyChanged(nameof(CanReview));
                OnPropertyChanged(nameof(CanConfirmPublish));
                RaiseCommandStates();
                StartPendingBodyCatalogCheck();
            }
        }
    }

    public bool HasLocalChanges
    {
        get => hasLocalChanges;
        private set
        {
            if (SetField(ref hasLocalChanges, value))
            {
                OnPropertyChanged(nameof(CanReview));
                RaiseCommandStates();
            }
        }
    }

    public ColonizationSystemSiteRowViewModel? SelectedSite
    {
        get => selectedSite;
        set
        {
            if (SetField(ref selectedSite, value))
            {
                removeSiteCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string NewSiteName
    {
        get => newSiteName;
        set
        {
            if (SetField(ref newSiteName, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(CanAddSite));
                addSiteCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanAddSite => CanEdit && !IsBusy && !string.IsNullOrWhiteSpace(NewSiteName);

    public bool CaptureUnknownSurfaceSites
    {
        get => captureUnknownSurfaceSites;
        set
        {
            if (SetField(ref captureUnknownSurfaceSites, value))
            {
                StatusMessage = value
                    ? "Surface discovery capture is active. Select settlements in Elite to add them locally."
                    : "Surface discovery capture is off.";
            }
        }
    }

    public int? ExpectedBodyCount => journalTracker?.ExpectedBodyCount;

    public int ScannedBodyCount => journalTracker?.ScannedBodyCount ?? 0;

    public bool IsBodyScanComplete => journalTracker?.IsBodyScanComplete == true;

    public string ScanSummary =>
        journalTracker is null
            ? "Journal scan context is not loaded."
            : (IsBodyScanComplete) switch
            {
                true => $"Body scan complete ({ScannedBodyCount:N0} scanned).",
                false => ExpectedBodyCount switch
                {
                    int expected => $"Body scans: {ScannedBodyCount:N0} of {expected:N0}.",
                    null => $"Body scans recorded: {ScannedBodyCount:N0}.",
                },
            };

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public IReadOnlyList<ColonizationSystemSiteConflict> Conflicts
    {
        get => conflicts;
        private set
        {
            if (SetField(ref conflicts, value))
            {
                OnPropertyChanged(nameof(HasConflicts));
            }
        }
    }

    public bool HasConflicts => Conflicts.Count > 0;

    public string ReviewSummary
    {
        get => reviewSummary;
        private set => SetField(ref reviewSummary, value);
    }

    public bool IsPublishConfirmationPending => pendingPlan is not null;

    public bool CanReview => CanEdit && HasLocalChanges && !IsBusy && !IsBodyImportConfirmationPending;

    public bool CanConfirmPublish =>
        pendingPlan?.CanPublish == true && !IsBusy && CanEdit && !string.IsNullOrWhiteSpace(context.RavenApiKey);

    /// <summary>Invalidates asynchronous work when the active system, dock, commander, or credentials change.</summary>
    public void UpdateContext(ColonizationSystemEditorContext updatedContext)
    {
        ArgumentNullException.ThrowIfNull(updatedContext);
        bool commanderChanged = !string.Equals(
            liveContext.CommanderName,
            updatedContext.CommanderName,
            StringComparison.OrdinalIgnoreCase
        );
        if (commanderChanged || liveContext.IsExternalDataEnabled != updatedContext.IsExternalDataEnabled)
        {
            CancelSystemCatalogRefresh();
        }
        liveContext = updatedContext;
        if (commanderChanged)
        {
            bodyCatalogCommanderConfirmed = true;
            bufferedJournalEvents.Clear();
            bufferedBodyJournalEvents.Clear();
            hasManualSystemSelection = false;
            RestoreSystemCatalog();
        }
        if (!hasManualSystemSelection)
        {
            SetField(
                ref systemNameInput,
                updatedContext.SystemName
                    ?? updatedContext.SystemAddress?.ToString(CultureInfo.InvariantCulture)
                    ?? string.Empty,
                nameof(SystemNameInput)
            );
        }
        ApplyEditorContext(hasManualSystemSelection ? SelectedSystemContext() : updatedContext);
        OnPropertyChanged(nameof(CanRefreshSystems));
        OnPropertyChanged(nameof(CanUseCurrentSystem));
        refreshSystemsCommand.RaiseCanExecuteChanged();
        useCurrentSystemCommand.RaiseCanExecuteChanged();
    }

    private void ApplyEditorContext(ColonizationSystemEditorContext updatedContext)
    {
        if (
            context.IsExternalDataEnabled != updatedContext.IsExternalDataEnabled
            || !string.Equals(context.CommanderName, updatedContext.CommanderName, StringComparison.OrdinalIgnoreCase)
            || context.RavenApiKey != updatedContext.RavenApiKey
        )
        {
            sessionVersion++;
        }
        bool changed = !string.Equals(
            GetLoadedContextIdentity(context),
            GetLoadedContextIdentity(updatedContext),
            StringComparison.Ordinal
        );
        if (changed || context.RavenApiKey != updatedContext.RavenApiKey)
        {
            contextVersion++;
        }
        context = updatedContext;
        if (changed)
        {
            ResetLoadedSystem();
        }

        StatusMessage = CanLoad
            ? (IsLoaded) switch
            {
                true => StatusMessage,
                false => "The selected system is ready to load from Raven Colonial.",
            }
            : GetUnavailableReason(context);
        OnPropertyChanged(nameof(CanLoad));
        OnPropertyChanged(nameof(SystemTitle));
        OnPropertyChanged(nameof(CanConfirmPublish));
        RaiseCommandStates();
    }

    public void ReportLinkFailure(string message)
    {
        StatusMessage = "The Raven system page could not be opened: " + message;
    }

    public void ApplyJournalEvents(IReadOnlyList<JournalEventEnvelope> journalEvents, bool allowBodyPublishing = true)
    {
        ArgumentNullException.ThrowIfNull(journalEvents);
        BufferJournalEvents(bufferedJournalEvents, journalEvents);
        BufferJournalEvents(bufferedBodyJournalEvents, journalEvents);

        ApplyBodyCatalogEvents(journalEvents, allowBodyPublishing);

        if (journalTracker is null || !CanEdit)
        {
            return;
        }

        List<ColonizationSystemSite> sites = SnapshotVisibleSites();
        int changed = journalTracker.ApplyJournalEvents(sites, journalEvents);
        RaiseScanProperties();
        if (changed > 0)
        {
            MarkLocalChange(
                $"Journal data enriched {changed:N0} Raven site entr{(changed == 1 ? "y" : "ies")} locally."
            );
            ReplaceVisibleSites(sites);
        }
    }

    private static void BufferJournalEvents(
        Queue<JournalEventEnvelope> buffer,
        IReadOnlyList<JournalEventEnvelope> entries
    )
    {
        foreach (JournalEventEnvelope entry in entries)
        {
            buffer.Enqueue(entry);
            while (buffer.Count > MaximumBufferedJournalEvents)
            {
                buffer.Dequeue();
            }
        }
    }

    public void UpdateStatus(EliteStatus? status)
    {
        latestStatus = status;
        if (journalTracker is null || !CanEdit)
        {
            return;
        }

        List<ColonizationSystemSite> sites = SnapshotVisibleSites();
        if (journalTracker.ApplyStatusDestination(sites, status, CaptureUnknownSurfaceSites))
        {
            MarkLocalChange("The selected Elite destination updated a Raven site locally.");
            ReplaceVisibleSites(sites);
        }
    }

    /// <summary>Loads the captured system workspace only while its initiating context remains active.</summary>
    public async Task LoadAsync()
    {
        if (!CanLoad)
        {
            StatusMessage = GetUnavailableReason(context);
            return;
        }

        BeginBodyCatalogLoad();
        int version = contextVersion;
        IsBusy = true;
        ClearReview();
        StatusMessage = "Loading the selected system from Raven Colonial...";
        try
        {
            ColonizationSystemRecord loaded = await client.GetSystemAsync(
                GetSystemIdentifier(),
                CancellationToken.None
            );
            if (version != contextVersion)
            {
                return;
            }
            if (!ColonizationSiteVisibility.CanLoadSystem(loaded.Architect, context.CommanderName))
            {
                ResetLoadedSystem();
                StatusMessage =
                    $"You are not the architect of this system ({loaded.Architect!.Trim()}). The system was not loaded.";
                return;
            }

            (loaded, string? importWarning) = await ImportMissingBodiesForLoadAsync(loaded);
            if (version != contextVersion)
            {
                return;
            }

            ApplyLoadedSystem(loaded);
            await LoadBodyJournalHistoryAsync(loaded, version);
            if (version != contextVersion)
            {
                return;
            }

            StatusMessage =
                importWarning
                ?? (
                    NeedsBodyImport
                        ? "Sites loaded read-only from Raven. Confirm a body import before using body-aware editing."
                        : $"Loaded {Sites.Count:N0} sites. Changes remain local until reviewed and confirmed."
                );
        }
        catch (Exception exception) when (IsExpectedFailure(exception))
        {
            if (version != contextVersion)
            {
                return;
            }
            StatusMessage = "The Raven system could not be loaded: " + exception.Message;
        }
        finally
        {
            isLoadingSystemForBodies = false;
            IsBusy = false;
        }
    }

    public void RequestBodyImport()
    {
        if (!NeedsBodyImport || HasLocalChanges || IsBusy)
        {
            return;
        }

        ClearReview();
        IsBodyImportConfirmationPending = true;
        StatusMessage =
            "Confirm to ask Raven Colonial to import this system's body catalog. No local sites will be published.";
    }

    /// <summary>Imports bodies for the reviewed system and prevents a late response from restoring obsolete state.</summary>
    public async Task ConfirmBodyImportAsync()
    {
        if (!IsBodyImportConfirmationPending || system is null || IsBusy)
        {
            return;
        }

        if (!ContextMatchesLoadedSystem())
        {
            CancelBodyImport();
            StatusMessage = "The live system changed. Reload before importing bodies.";
            return;
        }

        int version = contextVersion;
        IsBusy = true;
        StatusMessage = "Importing the system body catalog into Raven Colonial...";
        try
        {
            ColonizationSystemRecord imported = await client.ImportSystemBodiesAsync(
                GetSystemIdentifier(),
                CancellationToken.None
            );
            if (version != contextVersion)
            {
                return;
            }
            ApplyLoadedSystem(imported);
            IsBodyImportConfirmationPending = false;
            StatusMessage = imported.Bodies is null
                ? "Raven Colonial completed the request but returned no body catalog."
                : $"Imported {imported.Bodies.Count:N0} system bodies. No site edits were published.";
        }
        catch (Exception exception) when (IsExpectedFailure(exception))
        {
            if (version != contextVersion)
            {
                return;
            }
            StatusMessage = "The body catalog was not imported: " + exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void AddSite()
    {
        if (!CanAddSite)
        {
            return;
        }

        string name = NewSiteName.Trim();
        if (Sites.Any(site => string.Equals(site.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            StatusMessage = $"A site named '{name}' already exists.";
            return;
        }

        string id = CreateLocalSiteId();
        var row = new ColonizationSystemSiteRowViewModel(
            new ColonizationSystemSite
            {
                Id = id,
                Name = name,
                BodyNumber = -1,
                Status = ColonizationSystemSiteStatus.Plan,
            },
            catalogBuildTypes,
            buildCatalog
        );
        Subscribe(row);
        MarkLocalChange($"Added '{name}' locally.");
        Sites.Insert(0, row);
        SelectedSite = row;
        NewSiteName = string.Empty;
    }

    public void RemoveSelectedSite()
    {
        if (!CanEdit || SelectedSite is null || IsBusy)
        {
            return;
        }

        ColonizationSystemSiteRowViewModel removed = SelectedSite;
        MarkLocalChange($"Removed '{removed.Name}' locally.");
        Unsubscribe(removed);
        Sites.Remove(removed);
        SelectedSite = null;
    }

    /// <summary>Reconciles local edits against current Raven sites and retains the edited snapshot for confirmation.</summary>
    public async Task ReviewAsync()
    {
        if (!CanReview)
        {
            return;
        }

        if (!TryValidateSites(out List<ColonizationSystemSite>? edited, out string? validationMessage))
        {
            StatusMessage = validationMessage;
            return;
        }

        int version = contextVersion;
        List<ColonizationSystemSite> localSites = SnapshotSites();
        IsBusy = true;
        ClearReview();
        StatusMessage = "Refreshing Raven data and checking for concurrent changes...";
        try
        {
            ColonizationSystemRecord latest = await client.GetSystemAsync(
                GetSystemIdentifier(),
                CancellationToken.None
            );
            if (version != contextVersion || !SiteListsEqual(localSites, SnapshotSites()))
            {
                return;
            }
            ValidateLoadedSystem(latest);
            if (!CanCommanderEdit(latest, context.CommanderName))
            {
                StatusMessage = "Raven secured this system after it was loaded. No changes can be published.";
                CanEdit = false;
                return;
            }

            ColonizationSystemSiteReconciliationPlan plan = ColonizationSystemSiteReconciler.CreatePlan(
                baseline,
                latest.Sites,
                edited
            );
            Conflicts = plan.Conflicts;
            if (plan.Conflicts.Count > 0)
            {
                ReviewSummary =
                    $"Review found {plan.Conflicts.Count:N0} concurrent conflict(s). Reload and reapply those edits before publishing.";
                StatusMessage = "Concurrent Raven changes were preserved; nothing is ready to publish.";
                return;
            }

            if (!plan.HasChanges)
            {
                ApplyLoadedSystem(latest, applyJournalEnrichment: false);
                ReviewSummary = "The local workspace already matches Raven Colonial.";
                StatusMessage = "There are no Raven site changes to publish.";
                return;
            }

            pendingPlan = plan;
            pendingEditedSites = edited;
            pendingContextIdentity = GetContextIdentity(context);
            ReviewSummary =
                $"Ready to publish {plan.Update.UpdatedSites.Count:N0} update(s) and {plan.Update.DeletedSiteIds.Count:N0} deletion(s). {plan.UnchangedCount:N0} site(s) remain unchanged.";
            StatusMessage = string.IsNullOrWhiteSpace(context.RavenApiKey)
                ? "Review passed, but a saved Raven API key is required before publishing."
                : "Review passed. Confirm once more to publish these Raven site changes.";
            RaiseReviewProperties();
        }
        catch (Exception exception) when (IsExpectedFailure(exception))
        {
            if (version != contextVersion)
            {
                return;
            }
            StatusMessage = "The Raven site review could not be completed: " + exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Fetches and reconciles again immediately before publishing so changes made since Review are preserved.</summary>
    public async Task ConfirmPublishAsync()
    {
        if (!CanConfirmPublish || pendingPlan is null)
        {
            return;
        }

        if (
            !string.Equals(pendingContextIdentity, GetContextIdentity(context), StringComparison.Ordinal)
            || !ContextMatchesLoadedSystem()
        )
        {
            CancelPublish();
            StatusMessage = "The commander or live system changed. Review the edits again before publishing.";
            return;
        }

        IReadOnlyList<ColonizationSystemSite> edited = pendingEditedSites ?? SnapshotVisibleSites();
        string publishingCommander = context.CommanderName!;
        int publishingSession = sessionVersion;
        int version = contextVersion;
        List<ColonizationSystemSite> localSites = SnapshotSites();
        IsBusy = true;
        StatusMessage = "Publishing the confirmed site changes to Raven Colonial...";
        try
        {
            ColonizationSystemRecord latest = await client.GetSystemAsync(
                GetSystemIdentifier(),
                CancellationToken.None
            );
            if (version != contextVersion || !SiteListsEqual(localSites, SnapshotSites()))
            {
                return;
            }
            ValidateLoadedSystem(latest);
            if (!CanCommanderEdit(latest, context.CommanderName))
            {
                ClearReview();
                CanEdit = false;
                StatusMessage = "Raven secured this system after review. No changes were published.";
                return;
            }
            ColonizationSystemSiteReconciliationPlan plan = ColonizationSystemSiteReconciler.CreatePlan(
                baseline,
                latest.Sites,
                edited
            );
            if (plan.Conflicts.Count > 0)
            {
                ClearReview();
                Conflicts = plan.Conflicts;
                ReviewSummary = "Raven changed after review. Reload and review conflicting edits before publishing.";
                StatusMessage = "Concurrent Raven changes were preserved; nothing was published.";
                return;
            }
            if (!plan.HasChanges)
            {
                ApplyLoadedSystem(latest, applyJournalEnrichment: false);
                StatusMessage = "The local workspace already matches Raven Colonial.";
                return;
            }
            ColonizationSystemRecord updated = await client.UpdateSystemSitesAsync(
                GetSystemIdentifier(),
                plan.Update,
                context.RavenApiKey!,
                CancellationToken.None
            );
            if (publishingSession != sessionVersion)
            {
                return;
            }
            ValidateLoadedSystem(updated);
            SystemPublished?.Invoke(publishingCommander, updated);
            if (version != contextVersion)
            {
                return;
            }
            ApplyLoadedSystem(updated);
            StatusMessage =
                $"Raven Colonial accepted the update. Revision {updated.Revision:N0} now has {updated.Sites.Count:N0} sites.";
        }
        catch (Exception exception) when (IsExpectedFailure(exception))
        {
            if (version != contextVersion)
            {
                return;
            }
            StatusMessage = "The confirmed Raven update was not published: " + exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyLoadedSystem(ColonizationSystemRecord loaded, bool applyJournalEnrichment = true)
    {
        ValidateLoadedSystem(loaded);
        system = CloneSystem(loaded);
        bodies =
            system
                .Bodies?.OrderBy(body => body.Number)
                .Select(body => new ColonizationSystemBodyOptionViewModel(body.Number, body.Name))
                .ToArray()
            ?? [];
        baseline = loaded.Sites.Select(CloneSite).ToList();
        CanEdit = CanCommanderEdit(loaded, context.CommanderName);
        var editableSites = loaded.Sites.Select(CloneSite).ToList();
        if (applyJournalEnrichment)
        {
            journalTracker = new ColonizationSystemSiteJournalTracker(
                loaded.SystemAddress,
                loaded.Name,
                loaded.Bodies?.Select(body => body.Number)
            );
            if (CanEdit)
            {
                journalTracker.ApplyJournalEvents(editableSites, bufferedJournalEvents);
                journalTracker.ApplyStatusDestination(editableSites, latestStatus, CaptureUnknownSurfaceSites);
            }
        }

        SplitSitesForViewer(loaded.Sites, editableSites);
        HasLocalChanges = !SiteListsEqual(baseline, SnapshotSites());
        IsBodyImportConfirmationPending = false;
        ClearReview();
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(LoadedSystemAddress));
        OnPropertyChanged(nameof(SystemTitle));
        OnPropertyChanged(nameof(Architect));
        OnPropertyChanged(nameof(IsOpenSystem));
        OnPropertyChanged(nameof(NeedsBodyImport));
        OnPropertyChanged(nameof(Bodies));
        RaiseScanProperties();
    }

    private void ResetLoadedSystem()
    {
        ResetBodyCatalogWork();
        system = null;
        bodies = [];
        baseline = [];
        withheldSites = [];
        journalTracker = null;
        CanEdit = false;
        HasLocalChanges = false;
        IsBodyImportConfirmationPending = false;
        CaptureUnknownSurfaceSites = false;
        ReplaceRows([]);
        ClearReview();
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(LoadedSystemAddress));
        OnPropertyChanged(nameof(SystemTitle));
        OnPropertyChanged(nameof(Architect));
        OnPropertyChanged(nameof(IsOpenSystem));
        OnPropertyChanged(nameof(NeedsBodyImport));
        OnPropertyChanged(nameof(Bodies));
        RaiseScanProperties();
    }

    private void ReplaceRows(IEnumerable<ColonizationSystemSite> sites)
    {
        IsReplacingSites = true;
        try
        {
            foreach (ColonizationSystemSiteRowViewModel row in Sites)
            {
                Unsubscribe(row);
            }

            Sites.Clear();
            foreach (ColonizationSystemSite site in sites)
            {
                var row = new ColonizationSystemSiteRowViewModel(site, catalogBuildTypes, buildCatalog);
                Subscribe(row);
                Sites.Add(row);
            }

            SelectedSite = null;
        }
        finally
        {
            IsReplacingSites = false;
        }
        OnPropertyChanged(nameof(PlanningSnapshot));
    }

    private List<ColonizationSystemSite> SnapshotVisibleSites()
    {
        return Sites.Select(row => row.ToSite()).ToList();
    }

    private List<ColonizationSystemSite> SnapshotSites()
    {
        List<ColonizationSystemSite> sites = SnapshotVisibleSites();
        sites.AddRange(withheldSites.Select(CloneSite));
        return sites;
    }

    private void SplitSitesForViewer(
        IReadOnlyList<ColonizationSystemSite> loadedSites,
        List<ColonizationSystemSite> editableSites
    )
    {
        bool canManageAllSites = ColonizationSiteVisibility.CanLoadSystem(system?.Architect, context.CommanderName);
        if (canManageAllSites)
        {
            withheldSites = [];
            ReplaceRows(editableSites);
            return;
        }

        withheldSites = loadedSites
            .Where(site => !ColonizationSiteVisibility.CanViewerSeeSite(site, false, buildCatalog))
            .Select(CloneSite)
            .ToList();
        var withheldIds = withheldSites.Select(site => site.Id).ToHashSet(StringComparer.Ordinal);
        editableSites.RemoveAll(site =>
            withheldIds.Contains(site.Id) || !ColonizationSiteVisibility.CanViewerSeeSite(site, false, buildCatalog)
        );
        ReplaceRows(editableSites);
    }

    private void ReplaceVisibleSites(List<ColonizationSystemSite> sites)
    {
        bool canManageAllSites = ColonizationSiteVisibility.CanLoadSystem(system?.Architect, context.CommanderName);
        if (!canManageAllSites)
        {
            sites.RemoveAll(site => !ColonizationSiteVisibility.CanViewerSeeSite(site, false, buildCatalog));
        }

        ReplaceRows(sites);
    }

    private bool TryValidateSites(out List<ColonizationSystemSite> sites, out string message)
    {
        sites = SnapshotSites();
        message = string.Empty;
        ColonizationSystemSite? missingName = sites.FirstOrDefault(site => string.IsNullOrWhiteSpace(site.Name));
        if (missingName is not null)
        {
            message = "Every Raven site requires a name.";
            return false;
        }

        IGrouping<string, ColonizationSystemSite>? duplicate = sites
            .GroupBy(site => site.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            message = $"The site name '{duplicate.Key}' is duplicated.";
            return false;
        }

        var knownBodies = system?.Bodies?.Select(body => body.Number).ToHashSet();
        ColonizationSystemSite? invalidBody = sites.FirstOrDefault(site =>
            site.BodyNumber < -1
            || (site.BodyNumber >= 0 && knownBodies is { Count: > 0 } && !knownBodies.Contains(site.BodyNumber))
        );
        if (invalidBody is not null)
        {
            message =
                $"'{invalidBody.Name}' uses body number {invalidBody.BodyNumber}, which is not in the imported body catalog.";
            return false;
        }

        sites = sites
            .Select(site =>
                site with
                {
                    Id = site.Id.Trim(),
                    Name = site.Name.Trim(),
                    BuildType = NormalizeOptional(site.BuildType),
                    BuildId = NormalizeOptional(site.BuildId),
                }
            )
            .ToList();
        return true;
    }

    private void SitePropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (
            eventArgs.PropertyName
            is nameof(ColonizationSystemSiteRowViewModel.MarketIdText)
                or nameof(ColonizationSystemSiteRowViewModel.MarketIdWarning)
                or nameof(ColonizationSystemSiteRowViewModel.HasMarketIdWarning)
                or nameof(ColonizationSystemSiteRowViewModel.SelectedBuildType)
        )
        {
            return;
        }

        if (sender is ColonizationSystemSiteRowViewModel row)
        {
            MarkLocalChange($"Edited '{row.Name}' locally.");
        }
    }

    private void MarkLocalChange(string message)
    {
        HasLocalChanges = true;
        ClearReview();
        StatusMessage = message + " Review and confirmation are required to publish.";
    }

    private void Subscribe(ColonizationSystemSiteRowViewModel row)
    {
        row.PropertyChanged += SitePropertyChanged;
    }

    private void Unsubscribe(ColonizationSystemSiteRowViewModel row)
    {
        row.PropertyChanged -= SitePropertyChanged;
    }

    private void RequestBodyImportCommandState()
    {
        requestBodyImportCommand.RaiseCanExecuteChanged();
        confirmBodyImportCommand.RaiseCanExecuteChanged();
        cancelBodyImportCommand.RaiseCanExecuteChanged();
    }

    private void CancelBodyImport()
    {
        IsBodyImportConfirmationPending = false;
        StatusMessage = "Body import cancelled; Raven Colonial was not changed.";
    }

    private void CancelPublish()
    {
        ClearReview();
        StatusMessage = "Publish cancelled; all edits remain local.";
    }

    /// <summary>Clears both the retained publication plan and its originating edited snapshot.</summary>
    private void ClearReview()
    {
        pendingPlan = null;
        pendingEditedSites = null;
        pendingContextIdentity = null;
        Conflicts = [];
        ReviewSummary = string.Empty;
        RaiseReviewProperties();
    }

    private void RaiseReviewProperties()
    {
        OnPropertyChanged(nameof(IsPublishConfirmationPending));
        OnPropertyChanged(nameof(CanConfirmPublish));
        reviewCommand.RaiseCanExecuteChanged();
        confirmPublishCommand.RaiseCanExecuteChanged();
        cancelPublishCommand.RaiseCanExecuteChanged();
    }

    private void RaiseScanProperties()
    {
        OnPropertyChanged(nameof(ExpectedBodyCount));
        OnPropertyChanged(nameof(ScannedBodyCount));
        OnPropertyChanged(nameof(IsBodyScanComplete));
        OnPropertyChanged(nameof(ScanSummary));
    }

    private void RaiseCommandStates()
    {
        rediscoverBodiesCommand.RaiseCanExecuteChanged();
        updateScannedBodiesCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanRediscoverBodies));
        loadCommand.RaiseCanExecuteChanged();
        useCurrentSystemCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanUseCurrentSystem));
        RequestBodyImportCommandState();
        addSiteCommand.RaiseCanExecuteChanged();
        removeSiteCommand.RaiseCanExecuteChanged();
        RaiseReviewProperties();
    }

    private string GetSystemIdentifier()
    {
        return context.SystemAddress is > 0
            ? context.SystemAddress.Value.ToString(CultureInfo.InvariantCulture)
            : context.SystemName!.Trim();
    }

    private bool ContextMatchesLoadedSystem()
    {
        if (system is null)
        {
            return false;
        }

        return context.SystemAddress is > 0
            ? context.SystemAddress == system.SystemAddress
            : string.Equals(context.SystemName, system.Name, StringComparison.OrdinalIgnoreCase);
    }

    private string CreateLocalSiteId()
    {
        long value = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string id;
        do
        {
            id = $"y{value++}";
        } while (Sites.Any(site => string.Equals(site.Id, id, StringComparison.Ordinal)));
        return id;
    }

    private static bool CanCommanderEdit(ColonizationSystemRecord record, string? commanderName)
    {
        return ColonizationSiteVisibility.CanLoadSystem(record.Architect, commanderName);
    }

    private static void ValidateLoadedSystem(ColonizationSystemRecord loaded)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        if (loaded.SystemAddress <= 0 || string.IsNullOrWhiteSpace(loaded.Name))
        {
            throw new InvalidDataException("Raven Colonial returned an incomplete system identity.");
        }

        if (loaded.Sites is null || loaded.Sites.Any(site => site is null))
        {
            throw new InvalidDataException("Raven Colonial returned unnamed or duplicate system sites.");
        }

        IGrouping<string, ColonizationSystemSite>? duplicateId = loaded
            .Sites.Where(site => !string.IsNullOrWhiteSpace(site.Id))
            .GroupBy(site => site.Id, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        IGrouping<string, ColonizationSystemSite>? duplicateName = loaded
            .Sites.GroupBy(site => site.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (
            loaded.Sites.Any(site => string.IsNullOrWhiteSpace(site.Name))
            || duplicateId is not null
            || duplicateName is not null
        )
        {
            throw new InvalidDataException("Raven Colonial returned unnamed or duplicate system sites.");
        }
    }

    private static string GetContextIdentity(ColonizationSystemEditorContext value)
    {
        return string.Join(
            "|",
            value.IsExternalDataEnabled,
            value.CommanderName,
            value.SystemName,
            value.SystemAddress
        );
    }

    private static string GetLoadedContextIdentity(ColonizationSystemEditorContext value)
    {
        return GetContextIdentity(value);
    }

    private static string GetUnavailableReason(ColonizationSystemEditorContext value)
    {
        if (!value.IsExternalDataEnabled)
        {
            return "Enable Raven Colonial before loading a system.";
        }

        if (string.IsNullOrWhiteSpace(value.CommanderName))
        {
            return "An active commander profile is required.";
        }

        if (string.IsNullOrWhiteSpace(value.SystemName) && value.SystemAddress is not > 0)
        {
            return "Select or type a system before loading Raven sites.";
        }

        return "The Raven system context is incomplete.";
    }

    private static bool IsExpectedFailure(Exception exception)
    {
        return exception is HttpRequestException or InvalidDataException or TaskCanceledException;
    }

    private static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static ColonizationSystemRecord CloneSystem(ColonizationSystemRecord record)
    {
        return record with
        {
            Sites = record.Sites.Select(CloneSite).ToList(),
            Bodies = record.Bodies?.Select(CloneBody).ToList(),
            ExtensionData = CloneJsonMap(record.ExtensionData),
        };
    }

    private static ColonizationSystemBody CloneBody(ColonizationSystemBody body)
    {
        return body with
        {
            Parents = [.. body.Parents],
            Features = [.. body.Features],
            ExtensionData = CloneJsonMap(body.ExtensionData),
        };
    }

    private static ColonizationSystemSite CloneSite(ColonizationSystemSite site)
    {
        return site with { ExtensionData = CloneJsonMap(site.ExtensionData) };
    }

    private static Dictionary<string, JsonElement> CloneJsonMap(IReadOnlyDictionary<string, JsonElement> source)
    {
        return source.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal);
    }

    private static bool SiteListsEqual(List<ColonizationSystemSite> left, List<ColonizationSystemSite> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        return left.All(site =>
            right.Any(candidate =>
                string.Equals(site.Id, candidate.Id, StringComparison.Ordinal)
                && string.Equals(site.Name, candidate.Name, StringComparison.Ordinal)
                && site.BodyNumber == candidate.BodyNumber
                && string.Equals(site.BuildType, candidate.BuildType, StringComparison.Ordinal)
                && string.Equals(site.BuildId, candidate.BuildId, StringComparison.Ordinal)
                && site.MarketId == candidate.MarketId
                && site.Status == candidate.Status
            )
        );
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private sealed class DelegateCommand(Action execute, Func<bool> canExecute) : ICommand
    {
        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => canExecute();

        public void Execute(object? parameter)
        {
            if (CanExecute(parameter))
            {
                execute();
            }
        }

        public void RaiseCanExecuteChanged()
        {
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class AsyncCommand(Func<Task> execute, Func<bool> canExecute) : ICommand
    {
        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => canExecute();

        public async void Execute(object? parameter)
        {
            if (CanExecute(parameter))
            {
                await execute();
            }
        }

        public void RaiseCanExecuteChanged()
        {
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

public sealed class ColonizationSystemSiteRowViewModel : INotifyPropertyChanged
{
    private readonly IReadOnlyDictionary<string, JsonElement> extensionData;
    private string id;
    private string name;
    private int bodyNumber;
    private string? buildType;
    private string? buildId;
    private long? marketId;
    private string marketIdText;
    private string marketIdWarning = string.Empty;
    private readonly ColonizationBuildCatalog? buildCatalog;
    private ColonizationSystemSiteStatus status;
    private bool hasExplicitStatus;

    public ColonizationSystemSiteRowViewModel(
        ColonizationSystemSite site,
        IReadOnlyList<ColonizationSiteBuildTypeChoice>? catalogBuildTypes = null,
        ColonizationBuildCatalog? buildCatalog = null
    )
    {
        ArgumentNullException.ThrowIfNull(site);
        this.buildCatalog = buildCatalog;
        id = site.Id;
        name = site.Name;
        bodyNumber = site.BodyNumber;
        buildType = site.BuildType;
        buildId = site.BuildId;
        marketId = site.MarketId;
        marketIdText = FormatMarketId(site.MarketId);
        status = site.Status;
        hasExplicitStatus = site.HasExplicitStatus;
        extensionData = site.ExtensionData.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Clone(),
            StringComparer.Ordinal
        );
        AllowedBuildTypes = CreateAllowedBuildTypes(site.BuildType, catalogBuildTypes ?? [], buildCatalog);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<ColonizationSystemSiteStatus> AllowedStatuses { get; } =
        Enum.GetValues<ColonizationSystemSiteStatus>();

    public IReadOnlyList<ColonizationSiteBuildTypeChoice> AllowedBuildTypes { get; }

    public string Id
    {
        get => id;
        set => SetField(ref id, value ?? string.Empty);
    }

    public string Name
    {
        get => name;
        set => SetField(ref name, value ?? string.Empty);
    }

    public int BodyNumber
    {
        get => bodyNumber;
        set => SetField(ref bodyNumber, value);
    }

    public string? BuildType
    {
        get => buildType;
        set
        {
            if (string.Equals(buildType, value, StringComparison.Ordinal))
            {
                return;
            }

            SetField(ref buildType, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedBuildType)));
        }
    }

    public ColonizationSiteBuildTypeChoice? SelectedBuildType
    {
        get => ResolveSelectedBuildType();
        set
        {
            if (value is not { IsSelectable: true, Value: not null })
            {
                return;
            }

            if (
                ResolveSelectedBuildType() is { } current
                && string.Equals(current.Value, value.Value, StringComparison.OrdinalIgnoreCase)
            )
            {
                return;
            }

            BuildType = value.Value;
        }
    }

    private ColonizationSiteBuildTypeChoice? ResolveSelectedBuildType()
    {
        if (string.IsNullOrWhiteSpace(buildType))
        {
            return null;
        }

        string trimmed = buildType.Trim();
        ColonizationSiteBuildTypeChoice? exact = AllowedBuildTypes.FirstOrDefault(choice =>
            choice.IsSelectable && string.Equals(choice.Value, trimmed, StringComparison.OrdinalIgnoreCase)
        );
        if (exact is not null)
        {
            return exact;
        }

        if (
            !ColonizationBuildCatalog.IsProvisionalSiteBuildType(trimmed)
            && buildCatalog is not null
            && buildCatalog.TryResolveSiteBuildType(trimmed, out _, out string canonical)
        )
        {
            return AllowedBuildTypes.FirstOrDefault(choice =>
                choice.IsSelectable && string.Equals(choice.Value, canonical, StringComparison.OrdinalIgnoreCase)
            );
        }

        return null;
    }

    public string? BuildId
    {
        get => buildId;
        set => SetField(ref buildId, value);
    }

    public long? MarketId
    {
        get => marketId;
        set
        {
            if (marketId == value)
            {
                return;
            }

            SetField(ref marketId, value);
            string formatted = FormatMarketId(value);
            if (!string.Equals(marketIdText, formatted, StringComparison.Ordinal))
            {
                marketIdText = formatted;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MarketIdText)));
            }

            ClearMarketIdWarning();
        }
    }

    public string MarketIdText
    {
        get => marketIdText;
        set => SetMarketIdText(value);
    }

    public string MarketIdWarning => marketIdWarning;

    public bool HasMarketIdWarning => marketIdWarning.Length > 0;

    public ColonizationSystemSiteStatus Status
    {
        get => status;
        set
        {
            if (status != value)
            {
                hasExplicitStatus = true;
                SetField(ref status, value);
            }
        }
    }

    public ColonizationSystemSite ToSite()
    {
        return new ColonizationSystemSite
        {
            Id = Id,
            Name = Name,
            BodyNumber = BodyNumber,
            BuildType = BuildType,
            BuildId = BuildId,
            MarketId = MarketId,
            SerializedStatus = hasExplicitStatus ? Status : null,
            ExtensionData = extensionData.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Clone(),
                StringComparer.Ordinal
            ),
        };
    }

    private void SetMarketIdText(string? value)
    {
        string incoming = value ?? string.Empty;
        bool hadInvalidCharacters = incoming.Any(character => !char.IsAsciiDigit(character));
        string digits = new string(incoming.Where(char.IsAsciiDigit).ToArray());

        if (hadInvalidCharacters)
        {
            Trace.TraceWarning(
                $"InvalidCastException => Could not convert '{incoming}' (System.String) to System.Nullable`1[System.Int64]. System editor Market ID rejected non-numeric input."
            );
        }

        if (digits.Length == 0)
        {
            marketIdText = string.Empty;
            SetField(ref marketId, null, nameof(MarketId));
            ClearMarketIdWarning();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MarketIdText)));
            return;
        }

        if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed) || parsed < 0)
        {
            Trace.TraceWarning(
                $"InvalidCastException => Could not convert '{digits}' (System.String) to System.Nullable`1[System.Int64]. System editor Market ID is outside the Int64 range."
            );
            SetMarketIdWarning("That Market ID is too large.");
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MarketIdText)));
            return;
        }

        marketIdText = parsed.ToString(CultureInfo.InvariantCulture);
        SetField(ref marketId, parsed, nameof(MarketId));
        if (hadInvalidCharacters)
        {
            SetMarketIdWarning("Market ID accepts numbers only. Extra characters were removed.");
        }
        else
        {
            ClearMarketIdWarning();
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MarketIdText)));
    }

    private void SetMarketIdWarning(string message)
    {
        if (string.Equals(marketIdWarning, message, StringComparison.Ordinal))
        {
            return;
        }

        marketIdWarning = message;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MarketIdWarning)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasMarketIdWarning)));
    }

    private void ClearMarketIdWarning()
    {
        SetMarketIdWarning(string.Empty);
    }

    private static string FormatMarketId(long? value)
    {
        return value is null ? string.Empty : value.Value.ToString(CultureInfo.InvariantCulture);
    }

    internal static IReadOnlyList<ColonizationSiteBuildTypeChoice> CreateAllowedBuildTypes(
        string? original,
        IReadOnlyList<ColonizationSiteBuildTypeChoice> catalogBuildTypes,
        ColonizationBuildCatalog? buildCatalog = null
    )
    {
        ArgumentNullException.ThrowIfNull(catalogBuildTypes);
        var options = catalogBuildTypes.ToList();
        string? loaded = string.IsNullOrWhiteSpace(original) ? null : original.Trim();
        if (loaded is null)
        {
            return options;
        }

        string resolved =
            !ColonizationBuildCatalog.IsProvisionalSiteBuildType(loaded)
            && buildCatalog is not null
            && buildCatalog.TryResolveSiteBuildType(loaded, out _, out string canonical)
                ? canonical
                : loaded;
        if (
            options.Any(choice =>
                choice.IsSelectable
                && (
                    string.Equals(choice.Value, loaded, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(choice.Value, resolved, StringComparison.OrdinalIgnoreCase)
                )
            )
        )
        {
            return options;
        }

        options.Insert(0, ColonizationSiteBuildTypeChoice.Option(loaded, "Original"));
        options.Insert(0, ColonizationSiteBuildTypeChoice.Category("Original"));
        return options;
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed record ColonizationSiteBuildTypeChoice(
    string DisplayName,
    string SelectionLabel,
    string? Value,
    bool IsCategory
)
{
    public bool IsSelectable => !IsCategory && !string.IsNullOrWhiteSpace(Value);

    public bool IsOption => !IsCategory;

    public static ColonizationSiteBuildTypeChoice Category(string displayName)
    {
        return new ColonizationSiteBuildTypeChoice(displayName, displayName, null, true);
    }

    public static ColonizationSiteBuildTypeChoice Option(string value, string? buildDisplayName)
    {
        string trimmed = value.Trim();
        string selection =
            string.IsNullOrWhiteSpace(buildDisplayName)
            || string.Equals(trimmed, buildDisplayName, StringComparison.OrdinalIgnoreCase)
                ? trimmed
                : trimmed + " — " + buildDisplayName;
        return new ColonizationSiteBuildTypeChoice(trimmed, selection, trimmed, false);
    }

    public static IReadOnlyList<ColonizationSiteBuildTypeChoice> FromCatalog(ColonizationBuildCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var choices = new List<ColonizationSiteBuildTypeChoice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (
            ColonizationBuildLocation location in new[]
            {
                ColonizationBuildLocation.Orbital,
                ColonizationBuildLocation.Surface,
            }
        )
        {
            foreach (ColonizationBuildCost build in catalog.ForLocation(location))
            {
                List<string> layouts =
                [
                    .. build
                        .Layouts.Select(layout => layout.Trim())
                        .Where(layout => layout.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase),
                ];
                string buildType = build.BuildType.Trim();
                if (
                    buildType.Length > 0
                    && layouts.TrueForAll(layout =>
                        !string.Equals(layout, buildType, StringComparison.OrdinalIgnoreCase)
                    )
                )
                {
                    layouts.Insert(0, buildType);
                }

                var unused = layouts.Where(seen.Add).ToList();
                if (unused.Count == 0)
                {
                    continue;
                }

                choices.Add(Category($"{location} · Tier {build.Tier}: {build.DisplayName}"));
                foreach (string layout in unused)
                {
                    choices.Add(Option(layout, build.DisplayName));
                }
            }
        }

        return choices;
    }
}

public sealed record ColonizationSystemBodyOptionViewModel(int Number, string Name)
{
    public string Label => $"{Number}: {Name}";
}

public sealed record ColonizationSystemEditorContext(
    bool IsExternalDataEnabled,
    string? CommanderName,
    string? SystemName,
    long? SystemAddress,
    string? RavenApiKey
)
{
    public static ColonizationSystemEditorContext Unavailable { get; } = new(false, null, null, null, null);
}
