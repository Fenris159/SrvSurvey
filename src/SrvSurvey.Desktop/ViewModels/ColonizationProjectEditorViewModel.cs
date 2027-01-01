using System.Globalization;
using System.Windows.Input;
using SrvSurvey.Core.Colonization;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.ViewModels;

public sealed partial class ColonizationProjectEditorViewModel : WorkspaceObservable
{
    private readonly IRavenColonialClient client;
    private readonly ColonizationBuildCatalog buildCatalog;
    private readonly ColonizationProjectFactory projectFactory;
    private readonly ColonizationProjectPublisher projectPublisher;
    private readonly Func<ColonizationProject, IReadOnlyList<ColonizationFleetCarrier>, Task> onCreated;
    private readonly Lock contextLock = new();
    private int contextVersion;
    private int publicationVersion;
    private readonly WorkspaceAsyncCommand prepareCommand;
    private readonly WorkspaceAsyncCommand reviewCommand;
    private readonly WorkspaceAsyncCommand confirmCommand;
    private readonly WorkspaceCommand cancelReviewCommand;
    private ColonizationProjectEditorContext context = ColonizationProjectEditorContext.Unavailable;
    private IReadOnlyList<ColonizationBuildOptionViewModel> buildOptions = [];
    private IReadOnlyList<string> layouts = [];
    private IReadOnlyList<ColonizationSystemSiteOptionViewModel> systemSites = [];
    private ColonizationBuildLocation selectedLocation = ColonizationBuildLocation.Orbital;
    private ColonizationBuildOptionViewModel? selectedBuild;
    private string? selectedLayout;
    private ColonizationSystemSiteOptionViewModel? selectedSystemSite;
    private string projectName = string.Empty;
    private string architectName = string.Empty;
    private string notes = string.Empty;
    private const string InvalidBodyNumberMessage = "Body ID must be -1 for unknown or a non-negative integer.";

    private string bodyNumberText = "-1";
    private bool bodyNumberFollowsContext = true;
    private bool assigningBodyNumber;
    private bool bodyNameFollowsContext = true;
    private bool assigningBodyName;
    private bool projectNameMissing;
    private bool architectMissing;
    private bool architectFromRaven;
    private bool bodyIdMissing;
    private bool bodyIdFormatInvalid;
    private bool bodyNameMissing;
    private string bodyName = string.Empty;
    private string statusMessage = "A live construction depot is required before a project can be created.";
    private bool isPrepared;
    private bool isBusy;
    private bool interactionInFlight;
    private ColonizationProjectCreate? pendingProject;
    private string? pendingContextIdentity;
    private ColonizationProject? createdProject;
    private bool isSystemArchitect;
    private bool isNexusMember;
    private CancellationTokenSource? prepareCancellation;

    private bool CanCreateUnplannedProject => isSystemArchitect || isNexusMember;

    public ColonizationProjectEditorViewModel(
        IRavenColonialClient client,
        ColonizationBuildCatalog buildCatalog,
        Func<ColonizationProject, Task> onCreated
    )
        : this(client, buildCatalog, (project, _) => onCreated(project))
    {
        ArgumentNullException.ThrowIfNull(onCreated);
    }

    /// <summary>Creates an editor whose completion callback receives the build and acknowledged carrier additions.</summary>
    public ColonizationProjectEditorViewModel(
        IRavenColonialClient client,
        ColonizationBuildCatalog buildCatalog,
        Func<ColonizationProject, IReadOnlyList<ColonizationFleetCarrier>, Task> onCreated
    )
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        this.buildCatalog = buildCatalog ?? throw new ArgumentNullException(nameof(buildCatalog));
        this.onCreated = onCreated ?? throw new ArgumentNullException(nameof(onCreated));
        projectFactory = new ColonizationProjectFactory(this.buildCatalog);
        projectPublisher = new ColonizationProjectPublisher(this.client);
        Locations = Enum.GetValues<ColonizationBuildLocation>();
        prepareCommand = new WorkspaceAsyncCommand(
            PrepareAsync,
            () => !IsBusy && (IsPrepared || CanPrepare),
            preventReentrancy: false
        );
        reviewCommand = new WorkspaceAsyncCommand(ReviewAsync, () => CanReview, preventReentrancy: false);
        confirmCommand = new WorkspaceAsyncCommand(
            ConfirmCreateAsync,
            () => IsConfirmationPending && !IsBusy,
            preventReentrancy: false
        );
        cancelReviewCommand = new WorkspaceCommand(CancelReview, () => IsConfirmationPending && !IsBusy);
        PrepareCommand = prepareCommand;
        ReviewCommand = reviewCommand;
        ConfirmCommand = confirmCommand;
        CancelReviewCommand = cancelReviewCommand;
        AdditionalCommanders.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(AdditionalCommanders.Draft) or nameof(AdditionalCommanders.Value))
            {
                ClearConfirmation();
                OnPropertyChanged(nameof(IsDuplicateCommander));
                OnPropertyChanged(nameof(CommanderLinkHint));
                reviewCommand.Refresh();
            }
        };
        UpdateBuildOptions();
    }

    public ICommand PrepareCommand { get; }

    public ICommand ReviewCommand { get; }

    public ICommand ConfirmCommand { get; }

    public ICommand CancelReviewCommand { get; }

    public IReadOnlyList<ColonizationBuildLocation> Locations { get; }

    public bool CanPrepare => !IsBusy && CanPrepareContext(context);

    private static bool CanPrepareContext(ColonizationProjectEditorContext value) =>
        value.IsExternalDataEnabled
        && !string.IsNullOrWhiteSpace(value.CommanderName)
        && !string.IsNullOrWhiteSpace(value.SystemName)
        && value.StarPosition.Count == 3
        && value.Dock is { IsConstructionSite: true }
        && value.Depot is { IsComplete: false, IsFailed: false }
        && value.Dock.MarketId == value.Depot.MarketId
        && string.Equals(value.SystemName, value.Dock.SystemName, StringComparison.OrdinalIgnoreCase)
        && value.Depot.Resources.Count > 0;

    public bool IsPrepared
    {
        get => isPrepared;
        private set
        {
            if (SetField(ref isPrepared, value))
            {
                if (!value)
                {
                    AdditionalCommanders.Load(string.Empty);
                    AdditionalCommanders.Draft = string.Empty;
                }
                OnPropertyChanged(nameof(CommanderLinkHint));
                OnPropertyChanged(nameof(IsEditorVisible));
                OnPropertyChanged(nameof(PrepareButtonText));
                RaiseCommandStates();
            }
        }
    }

    public bool IsEditorVisible => IsPrepared;

    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (SetField(ref isBusy, value))
            {
                OnPropertyChanged(nameof(PrepareButtonText));
                OnPropertyChanged(nameof(ReviewButtonText));
                NotifyCarrierSelection();
                RaiseCommandStates();
            }
        }
    }

    public string PrepareButtonText =>
        (IsBusy, IsPrepared) switch
        {
            (true, _) => "Loading project context...",
            (_, true) => "Cancel",
            _ => "Prepare new project",
        };

    public string ReviewButtonText => IsBusy ? "Working..." : "Review project";

    public IReadOnlyList<ColonizationBuildOptionViewModel> BuildOptions
    {
        get => buildOptions;
        private set => SetField(ref buildOptions, value);
    }

    public IReadOnlyList<string> Layouts
    {
        get => layouts;
        private set => SetField(ref layouts, value);
    }

    public IReadOnlyList<ColonizationSystemSiteOptionViewModel> SystemSites
    {
        get => systemSites;
        private set => SetField(ref systemSites, value);
    }

    public ColonizationBuildLocation SelectedLocation
    {
        get => selectedLocation;
        set
        {
            if (value == selectedLocation || IsPlannedSiteSelected)
            {
                return;
            }

            selectedLocation = value;
            OnPropertyChanged();
            UpdateBuildOptions();
            ClearConfirmation();
        }
    }

    public ColonizationBuildOptionViewModel? SelectedBuild
    {
        get => selectedBuild;
        set
        {
            if (ReferenceEquals(selectedBuild, value) || IsPlannedSiteSelected)
            {
                return;
            }

            selectedBuild = value;
            OnPropertyChanged();
            UpdateLayouts();
            ClearConfirmation();
        }
    }

    public string? SelectedLayout
    {
        get => selectedLayout;
        set
        {
            if (string.Equals(selectedLayout, value, StringComparison.Ordinal) || IsPlannedSiteSelected)
            {
                return;
            }

            selectedLayout = value;
            OnPropertyChanged();
            ClearConfirmation();
        }
    }

    public ColonizationSystemSiteOptionViewModel? SelectedSystemSite
    {
        get => selectedSystemSite;
        set
        {
            if (ReferenceEquals(selectedSystemSite, value))
            {
                return;
            }

            if (!CanCreateUnplannedProject && value?.Site is null)
            {
                return;
            }

            selectedSystemSite = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsPlannedSiteSelected));
            OnPropertyChanged(nameof(IsBuildSelectionEnabled));
            if (value?.Site is null)
            {
                RestoreManualSelection();
            }
            else if (!ApplyPlannedSite(value.Site))
            {
                selectedSystemSite = CanCreateUnplannedProject
                    ? SystemSites.FirstOrDefault(option => option.Site is null)
                    : null;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsPlannedSiteSelected));
                OnPropertyChanged(nameof(IsBuildSelectionEnabled));
                RestoreManualSelection();
            }

            ClearConfirmation();
            RaiseCommandStates();
        }
    }

    public bool IsPlannedSiteSelected => SelectedSystemSite?.Site is not null;

    public bool IsBuildSelectionEnabled => CanCreateUnplannedProject && !IsPlannedSiteSelected;

    public SpanshSystemListViewModel AdditionalCommanders { get; } = new();

    public bool IsDuplicateCommander =>
        string.Equals(
            AdditionalCommanders.Draft.Trim(),
            context.CommanderName?.Trim(),
            StringComparison.OrdinalIgnoreCase
        )
        || AdditionalCommanders.Rows.Any(row =>
            string.Equals(row.Name, AdditionalCommanders.Draft.Trim(), StringComparison.OrdinalIgnoreCase)
        );

    public string CommanderLinkHint
    {
        get
        {
            if (!AdditionalCommanders.HasPendingEntry)
            {
                return LocalizationCatalog.TranslateTemplate(
                    "{0} is linked automatically. Adding other commanders is optional.",
                    context.CommanderName ?? string.Empty
                );
            }
            return IsDuplicateCommander
                ? "This commander is already included. Clear the name to continue."
                : "Add the commander or clear the name before reviewing.";
        }
    }

    private bool CanReview =>
        IsPrepared
        && !IsBusy
        && !IsConfirmationPending
        && !AdditionalCommanders.HasPendingEntry
        && (CanCreateUnplannedProject || IsPlannedSiteSelected);

    public string ProjectName
    {
        get => projectName;
        set
        {
            if (SetField(ref projectName, value ?? string.Empty))
            {
                if (!string.IsNullOrWhiteSpace(projectName))
                {
                    SetRequiredFlag(ref projectNameMissing, false, nameof(IsProjectNameMissing));
                }

                ClearConfirmation();
            }
        }
    }

    public string ArchitectName
    {
        get => architectName;
        set
        {
            if (SetField(ref architectName, value ?? string.Empty))
            {
                if (!string.IsNullOrWhiteSpace(architectName))
                {
                    SetRequiredFlag(ref architectMissing, false, nameof(IsArchitectMissing));
                }

                ClearConfirmation();
            }
        }
    }

    public string Notes
    {
        get => notes;
        set
        {
            if (SetField(ref notes, value ?? string.Empty))
            {
                ClearConfirmation();
            }
        }
    }

    public string BodyNumberText
    {
        get => bodyNumberText;
        set
        {
            if (SetField(ref bodyNumberText, value ?? string.Empty))
            {
                if (!assigningBodyNumber)
                {
                    bodyNumberFollowsContext = false;
                }

                if (!string.IsNullOrWhiteSpace(bodyNumberText))
                {
                    SetRequiredFlag(ref bodyIdMissing, false, nameof(IsBodyIdMissing));
                }

                SetRequiredFlag(ref bodyIdFormatInvalid, false, nameof(IsBodyIdFormatInvalid));
                ClearConfirmation();
            }
        }
    }

    public bool IsProjectNameMissing => projectNameMissing;

    public bool IsArchitectMissing => architectMissing;

    public bool IsArchitectReadOnly => architectFromRaven;

    public bool ShowArchitectWarning => !architectFromRaven;

    public bool IsBodyIdMissing => bodyIdMissing;

    public bool IsBodyIdFormatInvalid => bodyIdFormatInvalid;

    public bool IsBodyIdInvalid => bodyIdMissing || bodyIdFormatInvalid;

    public bool IsBodyNameMissing => bodyNameMissing;

    public string BodyName
    {
        get => bodyName;
        set
        {
            if (SetField(ref bodyName, value ?? string.Empty))
            {
                if (!assigningBodyName)
                {
                    bodyNameFollowsContext = false;
                }

                if (!string.IsNullOrWhiteSpace(bodyName))
                {
                    SetRequiredFlag(ref bodyNameMissing, false, nameof(IsBodyNameMissing));
                }

                ClearConfirmation();
            }
        }
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public bool IsConfirmationPending => pendingProject is not null;

    public string ConfirmationSummary =>
        pendingProject is null
            ? string.Empty
            : LocalizationCatalog.TranslateTemplate(
                "Publish {0} in {1} with {2} cargo remaining?{3}",
                pendingProject.BuildName,
                pendingProject.SystemName,
                pendingProject.Commodities.Values.Sum().ToString("N0", CultureInfo.CurrentCulture),
                LocalizationCatalog.TranslateLabel(CarrierConfirmationSummary) + CommanderConfirmationSummary
            );

    private string CommanderConfirmationSummary =>
        pendingProject is { Commanders.Count: > 1 }
            ? Environment.NewLine
                + LocalizationCatalog.TranslateTemplate(
                    "Linked commanders: {0}",
                    string.Join(", ", pendingProject.Commanders.Keys)
                )
            : string.Empty;

    public bool HasCreatedProject => createdProject is not null;

    public string CreatedProjectSummary =>
        createdProject is null ? string.Empty : $"Created {createdProject.BuildName} ({createdProject.BuildId}).";

    public string? CreatedProjectId => createdProject?.BuildId;

    public void ReportLinkFailure(string message)
    {
        StatusMessage = "The created Raven project could not be opened: " + message;
    }

    /// <summary>Invalidates asynchronous work when the active system, dock, commander, or credentials change.</summary>
    public void UpdateContext(ColonizationProjectEditorContext updatedContext)
    {
        ArgumentNullException.ThrowIfNull(updatedContext);
        int? previousBodyId;
        string? previousBodyName;
        bool identityChanged;
        bool ownerChanged;
        bool nexusAccessInvalidated;
        lock (contextLock)
        {
            string oldIdentity = GetContextIdentity(context);
            previousBodyId = context.CurrentBodyId;
            previousBodyName = context.CurrentBodyName;
            identityChanged = oldIdentity != GetContextIdentity(updatedContext);
            ownerChanged =
                context.IsExternalDataEnabled != updatedContext.IsExternalDataEnabled
                || !string.Equals(
                    context.CommanderName,
                    updatedContext.CommanderName,
                    StringComparison.OrdinalIgnoreCase
                )
                || context.RavenApiKey != updatedContext.RavenApiKey;
            bool apiKeyChanged = context.RavenApiKey != updatedContext.RavenApiKey;
            nexusAccessInvalidated = apiKeyChanged && isNexusMember && !isSystemArchitect;
            if (identityChanged || apiKeyChanged)
            {
                InvalidatePreparationLocked();
            }
            context = updatedContext;
        }
        if (ownerChanged)
        {
            publicationVersion++;
            createdProject = null;
            OnPropertyChanged(nameof(HasCreatedProject));
            OnPropertyChanged(nameof(CreatedProjectSummary));
            OnPropertyChanged(nameof(CreatedProjectId));
        }
        if (identityChanged || nexusAccessInvalidated)
        {
            ResetCarrierLinkSelection();
            IsPrepared = false;
            isSystemArchitect = false;
            isNexusMember = false;
            bodyNumberFollowsContext = true;
            bodyNameFollowsContext = true;
            SetArchitectFromRaven(false);
            OnPropertyChanged(nameof(IsBuildSelectionEnabled));
            pendingProject = null;
            pendingContextIdentity = null;
            OnPropertyChanged(nameof(IsConfirmationPending));
            OnPropertyChanged(nameof(ConfirmationSummary));
        }
        else if (
            IsPrepared
            && (bodyNumberFollowsContext || bodyNameFollowsContext)
            && (
                previousBodyId != updatedContext.CurrentBodyId
                || !string.Equals(previousBodyName, updatedContext.CurrentBodyName, StringComparison.Ordinal)
            )
        )
        {
            ApplyAutomaticBody(SelectedSystemSite?.Site);
        }

        StatusMessage = CanPrepare
            ? "A compatible live construction depot is ready."
            : GetUnavailableReason(updatedContext);
        OnPropertyChanged(nameof(CanPrepare));
        RaiseCommandStates();
    }

    public async Task PrepareAsync()
    {
        if (IsPrepared && !IsBusy && !interactionInFlight)
        {
            CancelPreparation();
            return;
        }
        if (!CanPrepare || interactionInFlight)
        {
            StatusMessage = GetUnavailableReason(context);
            return;
        }

        // Let the Prepare click finish before IsBusy disables that button.
        // Disabling the clicked button in the same turn can strand pointer capture,
        // so the window ignores later input until SrvSurvey is restarted.
        interactionInFlight = true;
        try
        {
            await Task.Yield();
            await LoadPreparedContextAsync();
        }
        finally
        {
            interactionInFlight = false;
        }
    }

    /// <summary>Prepares project choices from a captured context and discards obsolete asynchronous results.</summary>
    private async Task LoadPreparedContextAsync()
    {
        using var cancellation = new CancellationTokenSource();
        if (!TryBeginPreparation(cancellation, out int version, out ColonizationProjectEditorContext preparedContext))
        {
            StatusMessage = GetUnavailableReason(preparedContext);
            return;
        }
        ColonizationDockingSnapshot dock = preparedContext.Dock!;
        string systemName = preparedContext.SystemName!;
        IsBusy = true;
        StatusMessage = "Loading planned sites and architect from Raven Colonial...";
        try
        {
            Task<IReadOnlyList<ColonizationSystemSite>> sitesTask = client.GetSystemSitesAsync(
                systemName,
                cancellation.Token
            );
            Task<string?> architectTask = client.GetSystemArchitectAsync(systemName, cancellation.Token);
            await Task.WhenAll(sitesTask, architectTask);
            if (!IsVersionCurrent(version))
            {
                return;
            }
            string? architect = await architectTask;
            bool architectMatch = ColonizationSiteVisibility.CommanderIsArchitect(
                architect,
                preparedContext.CommanderName
            );
            (bool nexusMatch, bool nexusCheckFailed) = architectMatch
                ? (false, false)
                : await TryCheckNexusMembershipAsync(
                    dock.SystemAddress,
                    preparedContext.CommanderName,
                    preparedContext.RavenApiKey,
                    cancellation.Token
                );
            if (!IsVersionCurrent(version))
            {
                return;
            }
            isSystemArchitect = architectMatch;
            isNexusMember = nexusMatch;
            bool canCreateWithoutPlan = CanCreateUnplannedProject;
            ColonizationSystemSiteOptionViewModel[] planned = (await sitesTask)
                .Where(site => site.Status == ColonizationSystemSiteStatus.Plan)
                .Where(site => ColonizationSiteVisibility.CanViewerSeeSite(site, canCreateWithoutPlan, buildCatalog))
                .OrderBy(site => site.Name)
                .Select(site => new ColonizationSystemSiteOptionViewModel(site))
                .ToArray();
            SystemSites = canCreateWithoutPlan ? [ColonizationSystemSiteOptionViewModel.None, .. planned] : planned;
            selectedSystemSite = canCreateWithoutPlan ? SystemSites[0] : null;
            OnPropertyChanged(nameof(SelectedSystemSite));
            OnPropertyChanged(nameof(IsPlannedSiteSelected));
            OnPropertyChanged(nameof(IsBuildSelectionEnabled));
            ProjectName = dock.DefaultProjectName;
            bool fromRaven = !string.IsNullOrWhiteSpace(architect);
            ArchitectName = fromRaven ? architect!.Trim() : preparedContext.CommanderName ?? string.Empty;
            SetArchitectFromRaven(fromRaven);
            Notes = string.Empty;
            bodyNumberFollowsContext = true;
            bodyNameFollowsContext = true;
            ApplyAutomaticBody(null);
            selectedLocation = dock.StationName.StartsWith(
                ColonizationDockingSnapshot.PlanetaryConstructionSite,
                StringComparison.OrdinalIgnoreCase
            )
                ? ColonizationBuildLocation.Surface
                : ColonizationBuildLocation.Orbital;
            OnPropertyChanged(nameof(SelectedLocation));
            UpdateBuildOptions();
            IsPrepared = true;
            createdProject = null;
            OnPropertyChanged(nameof(HasCreatedProject));
            OnPropertyChanged(nameof(CreatedProjectSummary));
            OnPropertyChanged(nameof(CreatedProjectId));
            bool autoSelectedPlannedSite = false;
            if (planned.Length == 1)
            {
                SelectedSystemSite = SystemSites[canCreateWithoutPlan ? 1 : 0];
                autoSelectedPlannedSite = IsPlannedSiteSelected;
            }

            StatusMessage = PlannedSitesStatus(
                planned.Length,
                autoSelectedPlannedSite,
                canCreateWithoutPlan,
                nexusCheckFailed,
                string.IsNullOrWhiteSpace(preparedContext.RavenApiKey)
            );
        }
        catch (Exception exception)
            when (exception is HttpRequestException or InvalidDataException or OperationCanceledException)
        {
            if (IsVersionCurrent(version))
            {
                StatusMessage = "The new-project context could not be loaded: " + exception.Message;
            }
        }
        finally
        {
            ReleasePreparationCancellation(cancellation);
            IsBusy = false;
        }
    }

    private bool TryBeginPreparation(
        CancellationTokenSource cancellation,
        out int version,
        out ColonizationProjectEditorContext preparedContext
    )
    {
        lock (contextLock)
        {
            preparedContext = context;
            version = contextVersion;
            if (!CanPrepareContext(preparedContext))
            {
                return false;
            }
            prepareCancellation = cancellation;
            return true;
        }
    }

    private void ReleasePreparationCancellation(CancellationTokenSource cancellation)
    {
        lock (contextLock)
        {
            if (ReferenceEquals(prepareCancellation, cancellation))
            {
                prepareCancellation = null;
            }
        }
    }

    private void InvalidatePreparationLocked()
    {
        contextVersion++;
        prepareCancellation?.Cancel();
        prepareCancellation = null;
    }

    private bool IsVersionCurrent(int version)
    {
        lock (contextLock)
        {
            return version == contextVersion;
        }
    }

    private async Task<(bool IsMember, bool Failed)> TryCheckNexusMembershipAsync(
        long systemAddress,
        string? commanderName,
        string? ravenApiKey,
        CancellationToken cancellationToken
    )
    {
        try
        {
            bool isMember = await ColonizationSiteVisibility.IsCommanderNexusMemberAsync(
                client,
                systemAddress,
                commanderName,
                ravenApiKey,
                cancellationToken
            );
            return (isMember, false);
        }
        catch (Exception exception)
            when (exception is HttpRequestException or InvalidDataException
                || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            )
        {
            return (false, true);
        }
    }

    private static string PlannedSitesStatus(
        int count,
        bool autoSelectedPlannedSite,
        bool canCreateWithoutPlan,
        bool nexusCheckFailed,
        bool missingApiKey
    )
    {
        string message = count switch
        {
            0 => canCreateWithoutPlan
                ? "No planned Raven site is available; choose a build layout manually."
                : "No orbital planned Raven sites are available to link. Only the system architect or a Nexus member can start a build without a plan.",
            1 when autoSelectedPlannedSite => canCreateWithoutPlan
                ? "Loaded and selected the one planned Raven site."
                : "Loaded and selected the one orbital planned Raven site.",
            1 => canCreateWithoutPlan
                ? "The planned Raven site could not be matched to the local build catalog; configure the build manually."
                : "The orbital planned Raven site could not be matched to the local build catalog. Only the system architect or a Nexus member can start a build without a plan.",
            _ => canCreateWithoutPlan
                ? $"Loaded {count:N0} planned sites. Choose one or configure the build manually."
                : $"Loaded {count:N0} orbital planned sites. Choose one to link.",
        };
        if (canCreateWithoutPlan || autoSelectedPlannedSite || count > 1)
        {
            return message;
        }

        if (nexusCheckFailed)
        {
            return LocalizationCatalog.TranslateLabel(message)
                + " Raven Colonial could not verify Nexus membership; try again.";
        }

        if (missingApiKey)
        {
            return LocalizationCatalog.TranslateLabel(message)
                + " Save a Raven API key in Colonization settings to verify Nexus membership.";
        }

        return message;
    }

    private string? GetPlannedSiteRequirementError()
    {
        if (CanCreateUnplannedProject || IsPlannedSiteSelected)
        {
            return null;
        }

        return SystemSites.Any(option => option.Site is not null)
            ? "Choose a planned Raven site to link. Only the system architect or a Nexus member can start a build without a plan."
            : "Only the system architect or a Nexus member can start a build project without a planned Raven site.";
    }

    /// <summary>Validates the draft and selected carriers locally before recording a publish confirmation.</summary>
    public Task ReviewAsync()
    {
        if (!IsPrepared || IsBusy || AdditionalCommanders.HasPendingEntry)
        {
            return Task.CompletedTask;
        }

        if (CarrierSelectionError() is { } carrierError)
        {
            StatusMessage = carrierError;
            return Task.CompletedTask;
        }

        if (GetPlannedSiteRequirementError() is { } plannedSiteError)
        {
            StatusMessage = plannedSiteError;
            return Task.CompletedTask;
        }

        if (RejectIncompleteFields() is { } requiredMessage)
        {
            StatusMessage = requiredMessage;
            return Task.CompletedTask;
        }

        if (TryCreateProject() is not { } result)
        {
            return Task.CompletedTask;
        }

        if (!result.IsValid)
        {
            StatusMessage = string.Join(" ", result.Errors);
            return Task.CompletedTask;
        }

        ClearRequiredFieldFlags();
        pendingProject = result.Project;
        carrierConfirmationStale = false;
        pendingContextIdentity = GetContextIdentity(context);
        StatusMessage = "Review the summary, then confirm to publish this project.";
        OnPropertyChanged(nameof(IsConfirmationPending));
        OnPropertyChanged(nameof(ConfirmationSummary));
        RaiseCommandStates();
        return Task.CompletedTask;
    }

    /// <summary>Revalidates the reviewed context and starts one publication after the triggering UI click finishes.</summary>
    public async Task ConfirmCreateAsync()
    {
        if (pendingProject is null || IsBusy)
        {
            return;
        }

        if (CarrierSelectionError() is { } carrierError)
        {
            ClearConfirmation();
            StatusMessage = carrierError;
            return;
        }

        if (GetPlannedSiteRequirementError() is { } plannedSiteError)
        {
            ClearConfirmation();
            StatusMessage = plannedSiteError;
            return;
        }

        if (
            !CanPrepare || !string.Equals(pendingContextIdentity, GetContextIdentity(context), StringComparison.Ordinal)
        )
        {
            ClearConfirmation();
            StatusMessage = "The live construction context changed. Review the project again before publishing.";
            return;
        }

        if (RejectIncompleteFields() is { } requiredMessage)
        {
            ClearConfirmation();
            StatusMessage = requiredMessage;
            return;
        }

        if (TryCreateProject() is not { } refreshed)
        {
            ClearConfirmation();
            return;
        }

        if (!refreshed.IsValid || refreshed.Project is null)
        {
            ClearConfirmation();
            StatusMessage = string.Join(
                " ",
                refreshed.Errors.DefaultIfEmpty("The live construction requirements could not be refreshed.")
            );
            return;
        }

        pendingProject = refreshed.Project;
        OnPropertyChanged(nameof(ConfirmationSummary));

        if (interactionInFlight)
        {
            return;
        }

        // Same as Prepare: do not disable the Confirm button until its click has finished.
        interactionInFlight = true;
        try
        {
            await Task.Yield();
            if (pendingProject is null || IsBusy)
            {
                return;
            }

            await PublishPreparedProjectAsync();
        }
        finally
        {
            interactionInFlight = false;
        }
    }

    /// <summary>Publishes the prepared project and reports remote creation separately from follow-up cleanup failures.</summary>
    private async Task PublishPreparedProjectAsync()
    {
        if (pendingProject is not { } project)
        {
            return;
        }

        int version = publicationVersion;
        IReadOnlyList<ColonizationFleetCarrier> carriers = IncludeCarrierLinks ? SelectedCreationCarriers() : [];
        ColonizationProject? publishedProject = null;
        string? carrierMessage = null;
        IsBusy = true;
        StatusMessage = "Publishing the project to Raven Colonial...";
        try
        {
            ColonizationProjectPublishResult result = await projectPublisher.CreateAsync(
                project,
                context.RavenApiKey,
                CancellationToken.None
            );
            ColonizationProject? created = result.Project;
            if (version != publicationVersion)
            {
                return;
            }
            if (created is null)
            {
                StatusMessage = "Raven Colonial did not create the project. It may already exist.";
                return;
            }

            publishedProject = created;
            createdProject = created;
            pendingProject = null;
            pendingContextIdentity = null;
            IsPrepared = false;
            isSystemArchitect = false;
            isNexusMember = false;
            SetArchitectFromRaven(false);
            OnPropertyChanged(nameof(IsBuildSelectionEnabled));
            OnPropertyChanged(nameof(IsConfirmationPending));
            OnPropertyChanged(nameof(ConfirmationSummary));
            OnPropertyChanged(nameof(HasCreatedProject));
            OnPropertyChanged(nameof(CreatedProjectSummary));
            OnPropertyChanged(nameof(CreatedProjectId));
            (
                ColonizationProject linkedProject,
                string? linkMessage,
                IReadOnlyList<ColonizationFleetCarrier> linkedCarriers
            ) = await LinkCreatedProjectCarriersAsync(created, carriers, version);
            carrierMessage = linkMessage;
            if (version != publicationVersion)
            {
                return;
            }
            created = linkedProject;
            createdProject = created;
            await onCreated(created, linkedCarriers);
            if (version != publicationVersion)
            {
                return;
            }
            ReportCreatedProject(result, created, carrierMessage);
        }
        catch (Exception exception)
            when (exception
                    is HttpRequestException
                        or InvalidDataException
                        or InvalidOperationException
                        or TaskCanceledException
            )
        {
            if (version == publicationVersion)
            {
                ReportPublicationFailure(publishedProject, exception, carrierMessage);
            }
        }
        finally
        {
            if (carrierConfirmationStale)
            {
                ClearConfirmation();
            }
            IsBusy = false;
        }
    }

    /// <summary>Preserves carrier retry details when creation or a separate local cleanup step fails.</summary>
    private void ReportPublicationFailure(ColonizationProject? published, Exception exception, string? carrierMessage)
    {
        StatusMessage = published is null
            ? "The project was not created: " + exception.Message
            : $"Created {published.BuildName}, but its local refresh or cleanup failed: " + exception.Message;
        if (carrierMessage is not null)
        {
            StatusMessage += " " + carrierMessage;
        }
    }

    /// <summary>Combines creation, primary-site correction and carrier-link outcomes without hiding independent warnings.</summary>
    private void ReportCreatedProject(
        ColonizationProjectPublishResult result,
        ColonizationProject created,
        string? carrierMessage
    )
    {
        StatusMessage =
            result.Warning
            ?? (
                result.PrimarySiteOrderStatus == ColonizationPrimarySiteOrderStatus.Restored
                    ? $"Created {created.BuildName} and restored the existing primary port to the first position."
                    : $"Created {created.BuildName}. It was added to the active project list."
            );
        if (carrierMessage is not null)
        {
            StatusMessage += " " + carrierMessage;
        }
    }

    private void CancelReview()
    {
        pendingProject = null;
        pendingContextIdentity = null;
        StatusMessage = "Project review cancelled; nothing was published.";
        OnPropertyChanged(nameof(IsConfirmationPending));
        OnPropertyChanged(nameof(ConfirmationSummary));
        RaiseCommandStates();
    }

    private void CancelPreparation()
    {
        lock (contextLock)
        {
            InvalidatePreparationLocked();
        }
        ClearConfirmation();
        IsPrepared = false;
        selectedSystemSite = null;
        SystemSites = [];
        OnPropertyChanged(nameof(SelectedSystemSite));
        OnPropertyChanged(nameof(IsPlannedSiteSelected));
        isSystemArchitect = false;
        isNexusMember = false;
        OnPropertyChanged(nameof(IsBuildSelectionEnabled));
        ProjectName = string.Empty;
        ArchitectName = string.Empty;
        Notes = string.Empty;
        SetArchitectFromRaven(false);
        bodyNumberFollowsContext = true;
        bodyNameFollowsContext = true;
        AssignBodyNumber("-1");
        AssignBodyName(string.Empty);
        ClearRequiredFieldFlags();
        selectedLocation = ColonizationBuildLocation.Orbital;
        OnPropertyChanged(nameof(SelectedLocation));
        UpdateBuildOptions();
        StatusMessage = "Project preparation cancelled; nothing was published.";
        RaiseCommandStates();
    }

    private bool ApplyPlannedSite(ColonizationSystemSite? site)
    {
        if (site is null)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(site.BuildType))
        {
            StatusMessage = "The planned site does not identify a build layout.";
            return false;
        }

        var depotRequired = context
            .Depot?.Resources.GroupBy(resource => resource.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => (int)Math.Min(int.MaxValue, group.Sum(resource => (long)resource.RequiredAmount)),
                StringComparer.OrdinalIgnoreCase
            );
        if (
            !buildCatalog.TryResolveSiteBuildType(
                site.BuildType,
                depotRequired,
                context.Depot?.TotalRequired ?? 0,
                out ColonizationBuildCost? build,
                out string resolvedLayout
            )
        )
        {
            StatusMessage = $"The planned site layout '{site.BuildType}' is not in the local build catalog.";
            return false;
        }

        selectedLocation = build.Location;
        OnPropertyChanged(nameof(SelectedLocation));
        UpdateBuildOptions();
        selectedBuild = BuildOptions.First(option =>
            string.Equals(option.Build.BuildType, build.BuildType, StringComparison.OrdinalIgnoreCase)
        );
        OnPropertyChanged(nameof(SelectedBuild));
        UpdateLayouts();
        selectedLayout =
            Layouts.FirstOrDefault(layout =>
                string.Equals(
                    ColonizationBuildCatalog.NormalizeSiteBuildTypeKey(layout),
                    resolvedLayout,
                    StringComparison.OrdinalIgnoreCase
                )
            ) ?? selectedLayout;

        OnPropertyChanged(nameof(SelectedLayout));
        ApplyAutomaticBody(site);
        if (context.Dock?.IsPrimaryPortShip == true)
        {
            ProjectName = site.Name;
        }

        return true;
    }

    private void RestoreManualSelection()
    {
        ProjectName = context.Dock?.DefaultProjectName ?? string.Empty;
        ApplyAutomaticBody(null);
        selectedLocation =
            context.Dock?.StationName.StartsWith(
                ColonizationDockingSnapshot.PlanetaryConstructionSite,
                StringComparison.OrdinalIgnoreCase
            ) == true
                ? ColonizationBuildLocation.Surface
                : ColonizationBuildLocation.Orbital;
        OnPropertyChanged(nameof(SelectedLocation));
        UpdateBuildOptions();
    }

    private void UpdateBuildOptions()
    {
        BuildOptions = buildCatalog
            .ForLocation(SelectedLocation)
            .Select(build => new ColonizationBuildOptionViewModel(build))
            .ToArray();
        selectedBuild = BuildOptions.Count > 0 ? BuildOptions[0] : null;
        OnPropertyChanged(nameof(SelectedBuild));
        UpdateLayouts();
    }

    private void UpdateLayouts()
    {
        Layouts = SelectedBuild?.Build.Layouts ?? [];
        selectedLayout = Layouts.Count > 0 ? Layouts[0] : null;
        OnPropertyChanged(nameof(SelectedLayout));
    }

    /// <summary>Drops the pending publish and stale-carrier marker so a later submit requires another review.</summary>
    private void ClearConfirmation()
    {
        carrierConfirmationStale = false;
        if (pendingProject is null)
        {
            return;
        }

        pendingProject = null;
        pendingContextIdentity = null;
        OnPropertyChanged(nameof(IsConfirmationPending));
        OnPropertyChanged(nameof(ConfirmationSummary));
        RaiseCommandStates();
    }

    private string? RejectIncompleteFields()
    {
        bool projectMissing = string.IsNullOrWhiteSpace(ProjectName);
        bool architectNameMissing = string.IsNullOrWhiteSpace(ArchitectName);
        bool idMissing = string.IsNullOrWhiteSpace(BodyNumberText);
        bool idFormatInvalid =
            !idMissing
            && (
                !int.TryParse(
                    BodyNumberText.Trim(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out int bodyNumber
                )
                || bodyNumber < -1
            );
        bool nameMissing = string.IsNullOrWhiteSpace(BodyName);
        SetRequiredFlag(ref projectNameMissing, projectMissing, nameof(IsProjectNameMissing));
        SetRequiredFlag(ref architectMissing, architectNameMissing, nameof(IsArchitectMissing));
        SetRequiredFlag(ref bodyIdMissing, idMissing, nameof(IsBodyIdMissing));
        SetRequiredFlag(ref bodyIdFormatInvalid, idFormatInvalid, nameof(IsBodyIdFormatInvalid));
        SetRequiredFlag(ref bodyNameMissing, nameMissing, nameof(IsBodyNameMissing));
        if (projectMissing || architectNameMissing || idMissing || nameMissing)
        {
            return idFormatInvalid
                ? "This field is required. " + LocalizationCatalog.TranslateLabel(InvalidBodyNumberMessage)
                : "This field is required.";
        }

        return idFormatInvalid ? InvalidBodyNumberMessage : null;
    }

    private void ClearRequiredFieldFlags()
    {
        SetRequiredFlag(ref projectNameMissing, false, nameof(IsProjectNameMissing));
        SetRequiredFlag(ref architectMissing, false, nameof(IsArchitectMissing));
        SetRequiredFlag(ref bodyIdMissing, false, nameof(IsBodyIdMissing));
        SetRequiredFlag(ref bodyIdFormatInvalid, false, nameof(IsBodyIdFormatInvalid));
        SetRequiredFlag(ref bodyNameMissing, false, nameof(IsBodyNameMissing));
    }

    private void SetArchitectFromRaven(bool fromRaven)
    {
        if (architectFromRaven == fromRaven)
        {
            return;
        }

        architectFromRaven = fromRaven;
        OnPropertyChanged(nameof(IsArchitectReadOnly));
        OnPropertyChanged(nameof(ShowArchitectWarning));
    }

    private void SetRequiredFlag(ref bool field, bool missing, string propertyName)
    {
        if (field != missing)
        {
            field = missing;
            OnPropertyChanged(propertyName);
        }

        if (propertyName is nameof(IsBodyIdMissing) or nameof(IsBodyIdFormatInvalid))
        {
            OnPropertyChanged(nameof(IsBodyIdInvalid));
        }
    }

    private ColonizationProjectCreateResult? TryCreateProject()
    {
        if (
            !int.TryParse(BodyNumberText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int bodyNumber)
            || bodyNumber < -1
        )
        {
            StatusMessage = InvalidBodyNumberMessage;
            return null;
        }

        var draft = new ColonizationProjectDraft(
            context.CommanderName ?? string.Empty,
            context.SystemName ?? string.Empty,
            context.StarPosition,
            SelectedLayout ?? string.Empty,
            ProjectName,
            ArchitectName,
            Notes,
            bodyNumber,
            BodyName,
            SelectedSystemSite?.Site?.Id
        );
        ColonizationProjectCreateResult result = projectFactory.Create(draft, context.Dock, context.Depot);
        foreach (SpanshDestinationViewModel commander in AdditionalCommanders.Rows)
        {
            result.Project?.Commanders.TryAdd(commander.Name, []);
        }
        return result;
    }

    private void ApplyAutomaticBody(ColonizationSystemSite? site)
    {
        if (context.CurrentBodyId is >= 0)
        {
            if (bodyNumberFollowsContext)
            {
                AssignBodyNumber(context.CurrentBodyId.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (bodyNameFollowsContext)
            {
                AssignBodyName(context.CurrentBodyName ?? string.Empty);
            }

            return;
        }

        if (site?.BodyNumber is >= 0)
        {
            if (bodyNumberFollowsContext)
            {
                AssignBodyNumber(site.BodyNumber.ToString(CultureInfo.InvariantCulture));
            }

            if (bodyNameFollowsContext)
            {
                AssignBodyName(site.BodyName?.Trim() ?? string.Empty);
            }

            return;
        }

        if (bodyNumberFollowsContext)
        {
            AssignBodyNumber("-1");
        }

        if (bodyNameFollowsContext)
        {
            AssignBodyName(string.Empty);
        }
    }

    private void AssignBodyNumber(string value)
    {
        assigningBodyNumber = true;
        try
        {
            BodyNumberText = value;
            bodyNumberFollowsContext = true;
        }
        finally
        {
            assigningBodyNumber = false;
        }
    }

    private void AssignBodyName(string value)
    {
        assigningBodyName = true;
        try
        {
            BodyName = value;
            bodyNameFollowsContext = true;
        }
        finally
        {
            assigningBodyName = false;
        }
    }

    private static string GetContextIdentity(ColonizationProjectEditorContext value)
    {
        // Stable site identity only. Live depot progress/resource ticks must not wipe an
        // in-progress create form while the commander remains at the same construction site.
        return string.Join(
            "|",
            value.IsExternalDataEnabled,
            value.CommanderName,
            value.SystemName,
            value.StarPosition.Count == 3 ? value.StarPosition[0] : null,
            value.StarPosition.Count == 3 ? value.StarPosition[1] : null,
            value.StarPosition.Count == 3 ? value.StarPosition[2] : null,
            value.Dock?.MarketId,
            value.Dock?.SystemAddress,
            value.Dock?.SystemName,
            value.Dock?.StationName,
            value.Depot?.MarketId,
            value.Depot?.IsComplete,
            value.Depot?.IsFailed
        );
    }

    private static string GetUnavailableReason(ColonizationProjectEditorContext value)
    {
        if (!value.IsExternalDataEnabled)
        {
            return "Enable Raven Colonial before preparing a project.";
        }

        if (string.IsNullOrWhiteSpace(value.CommanderName))
        {
            return "An active commander profile is required.";
        }

        if (value.Dock is not { IsConstructionSite: true })
        {
            return "Dock at a colonization construction site first.";
        }

        if (value.Depot is null)
        {
            return "Open Construction Services to load required commodities.";
        }

        if (value.Depot.MarketId != value.Dock.MarketId)
        {
            return "The loaded construction requirements are stale.";
        }

        if (value.Depot.IsComplete || value.Depot.IsFailed)
        {
            return "The current construction depot is no longer active.";
        }

        if (!string.Equals(value.SystemName, value.Dock.SystemName, StringComparison.OrdinalIgnoreCase))
        {
            return "The current system does not match the construction site.";
        }

        if (value.StarPosition.Count != 3)
        {
            return "The current system position is not available.";
        }

        return "The live construction context is incomplete.";
    }

    private void RaiseCommandStates()
    {
        prepareCommand.Refresh();
        reviewCommand.Refresh();
        confirmCommand.Refresh();
        cancelReviewCommand.Refresh();
    }
}

public sealed record ColonizationProjectEditorContext(
    bool IsExternalDataEnabled,
    string? CommanderName,
    string? SystemName,
    IReadOnlyList<double> StarPosition,
    ColonizationDockingSnapshot? Dock,
    ColonizationConstructionDepotSnapshot? Depot,
    string? RavenApiKey = null,
    int? CurrentBodyId = null,
    string? CurrentBodyName = null
)
{
    public static ColonizationProjectEditorContext Unavailable { get; } = new(false, null, null, [], null, null, null);
}

public sealed record ColonizationBuildOptionViewModel(ColonizationBuildCost Build)
{
    public string DisplayName => $"Tier {Build.Tier}: {Build.DisplayName}";
}

public sealed record ColonizationSystemSiteOptionViewModel(ColonizationSystemSite? Site)
{
    public static ColonizationSystemSiteOptionViewModel None { get; } = new((ColonizationSystemSite?)null);

    public string DisplayName => Site is null ? "None - configure manually" : $"{Site.Name} ({Site.BuildType})";
}
