using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia.Threading;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Search;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class BoxelSearchViewModel : WorkspaceObservable
{
    private const string Unavailable = "\u2014";
    private const int SystemsPerPage = 10;
    private const int MaximumLastSystemAvailable = 99_999;
    private const int LargeAuditConfirmationThreshold = 1_000;

    private readonly IBoxelSearchSession session;
    private readonly TimeProvider timeProvider;
    private readonly ISystemNameSuggestionClient? systemNameSuggestionClient;
    private readonly TimeSpan systemSuggestionDelay;
    private readonly KnownSystemAddressCatalog knownSystems;
    private readonly BoxelSurveyStatsCoordinator? surveyStats;
    private BoxelSearchSessionSearchSnapshot searchState;
    private readonly Dictionary<string, BoxelNavigationOptionViewModel> navigationOptions = new(StringComparer.Ordinal);
    private readonly WorkspaceAsyncCommand activateCommand;
    private readonly WorkspaceAsyncCommand disableCommand;
    private readonly WorkspaceAsyncCommand refreshCommand;
    private readonly WorkspaceAsyncCommand copyNextCommand;
    private readonly WorkspaceAsyncCommand markNextEmptyCommand;
    private readonly WorkspaceAsyncCommand applyLastSystemAvailableCommand;
    private readonly WorkspaceAsyncCommand nextJumpPageCommand;
    private readonly WorkspaceAsyncCommand previousSystemPageCommand;
    private readonly WorkspaceAsyncCommand nextSystemPageCommand;
    private readonly WorkspaceAsyncCommand navigateParentCommand;
    private readonly WorkspaceAsyncCommand navigatePreviousCommand;
    private readonly WorkspaceAsyncCommand navigateNextCommand;
    private readonly WorkspaceAsyncCommand auditAllCommand;
    private readonly WorkspaceAsyncCommand cancelAuditCommand;
    private string topBoxelText = string.Empty;
    private IReadOnlyList<SystemNameSuggestion> systemNameSuggestions = [];
    private int selectedSystemSuggestionIndex = -1;
    private bool isSearchingSystemSuggestions;
    private string systemSuggestionStatus = string.Empty;
    private long selectedSystemAddress;
    private string? selectedSystemName;
    private CancellationTokenSource? systemSuggestionCancellation;
    private string lowMassCode = "c";
    private DateTimeOffset startedOn = new(DateTime.Today);
    private bool skipAlreadyVisited;
    private bool skipKnownToSpansh;
    private bool completeOnFssAllBodies;
    private bool autoCopy;
    private bool sortDescending;
    private bool showOnlyDeferred;
    private bool suppressOptionPersistence;
    private bool isNewSearchConfiguration;
    private bool hasSearchTopologyDraft;
    private bool isSwitchingProfile;
    private SearchStartDateOrigin searchStartDateOrigin;
    private SetBoxelCompletionRules? pendingCompletionRules;
    private bool isBusy;
    private bool isAuditing;
    private bool confirmLargeAudit;
    private string statusMessage = "Waiting for a commander profile.";
    private string currentBoxelName = Unavailable;
    private string currentBoxelDescription = string.Empty;
    private string nextSystem = Unavailable;
    private string lastSystemAvailable = "0";
    private bool hasUnappliedLastSystemAvailableEdit;
    private bool setLastSystemManually;
    private volatile bool isActivating;
    private string systemProgress = "0 of 0 complete";
    private string boxelProgress = "0 of 0 boxels complete";
    private string searchSize = "Enter a generated system name.";
    private string currentSystemName = Unavailable;
    private long? currentSystemAddress;
    private string systemListNote = string.Empty;
    private string systemPageText = "Page 1 of 1";
    private IReadOnlyList<int> systemPageNumbers = [1];
    private int[] orderedSystemNumbers = [];
    private Dictionary<int, int> systemNumberPositions = [];
    private int currentDeferredSystemCount;
    private int systemPageIndex;
    private string? systemPagePrefix;
    private string? systemPageTarget;
    private int? systemPageTargetIndex;
    private bool showNextSystemPageOnUpdate;
    private string auditDescription = "Activate a boxel search to audit its full area.";
    private string auditProgress = "No full-area audit has run in this session.";
    private int auditProcessed;
    private int auditTotal = 1;
    private GalacticCoordinate? currentPosition;
    private IReadOnlyList<BoxelSystemRowViewModel> systems = [];
    private IReadOnlyList<BoxelNavigationOptionViewModel> childBoxels = [];
    private IReadOnlyList<BoxelNavigationOptionViewModel> breadcrumbBoxels = [];
    private BoxelNavigationOptionViewModel? currentHierarchyBoxel;
    private BoxelNavigationOptionViewModel? parentBoxel;
    private BoxelNavigationOptionViewModel? previousSiblingBoxel;
    private BoxelNavigationOptionViewModel? nextSiblingBoxel;
    private string siblingPosition = "Search root";
    private IReadOnlyList<string> searchPrefixes = [];
    private bool surveyStatsUnsubscribed;
    private bool sessionUnsubscribed;
    private Task pendingOptionUpdate = Task.CompletedTask;
    private long appliedSessionVersion = -1;
    private long appliedProfileGeneration = -1;
    private NavRouteSnapshot? latestRoute;
    private EliteStatus? status;
    private string? musicTrack;
    private StatusDestination? lastDestination;
    private string destinationStatus = "No Galaxy Map destination selected";
    private bool isDestinationValid;
    private string? lastCopiedSystemName;
    private string statsGlanceText = string.Empty;

    public BoxelSearchViewModel(
        IBoxelSearchSession session,
        KnownSystemAddressCatalog? knownSystems = null,
        ISystemNameSuggestionClient? systemNameSuggestionClient = null,
        TimeSpan? systemSuggestionDelay = null,
        BoxelSurveyStatsCoordinator? surveyStats = null,
        TimeProvider? timeProvider = null
    )
    {
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        this.timeProvider = timeProvider ?? TimeProvider.System;
        searchState = session.Current.Search;
        this.session.Changed += OnSessionChanged;
        this.surveyStats = surveyStats;
        this.surveyStats?.Changed += OnSurveyStatsChanged;

        this.systemNameSuggestionClient = systemNameSuggestionClient;
        this.systemSuggestionDelay = systemSuggestionDelay ?? TimeSpan.FromMilliseconds(450);
        ArgumentOutOfRangeException.ThrowIfLessThan(this.systemSuggestionDelay, TimeSpan.Zero);
        this.knownSystems = knownSystems ?? KnownSystemAddressCatalog.Empty;
        activateCommand = new WorkspaceAsyncCommand(ActivateAsync, CanActivate, preventReentrancy: false);
        ActivateCommand = activateCommand;
        disableCommand = new WorkspaceAsyncCommand(DisableAsync, CanDisable, preventReentrancy: false);
        DisableCommand = disableCommand;
        refreshCommand = new WorkspaceAsyncCommand(RefreshCurrentAsync, CanUseActiveSearch, preventReentrancy: false);
        RefreshCommand = refreshCommand;
        copyNextCommand = new WorkspaceAsyncCommand(CopyNextSystemAsync, CanCopyNext, preventReentrancy: false);
        CopyNextCommand = copyNextCommand;
        markNextEmptyCommand = new WorkspaceAsyncCommand(
            MarkNextEmptyAsync,
            CanUseActiveSearch,
            preventReentrancy: false
        );
        MarkNextEmptyCommand = markNextEmptyCommand;
        applyLastSystemAvailableCommand = new WorkspaceAsyncCommand(
            ApplyLastSystemAvailableAsync,
            CanApplyLastSystemAvailable,
            preventReentrancy: false
        );
        ApplyLastSystemAvailableCommand = applyLastSystemAvailableCommand;
        nextJumpPageCommand = new WorkspaceAsyncCommand(
            ShowNextJumpPageAsync,
            CanShowNextJumpPage,
            preventReentrancy: false
        );
        NextJumpPageCommand = nextJumpPageCommand;
        previousSystemPageCommand = new WorkspaceAsyncCommand(
            () => ChangeSystemPageAsync(-1),
            () => !IsBusy && systemPageIndex > 0,
            preventReentrancy: false
        );
        PreviousSystemPageCommand = previousSystemPageCommand;
        nextSystemPageCommand = new WorkspaceAsyncCommand(
            () => ChangeSystemPageAsync(1),
            () => !IsBusy && systemPageIndex + 1 < SystemPageCount,
            preventReentrancy: false
        );
        NextSystemPageCommand = nextSystemPageCommand;
        navigateParentCommand = new WorkspaceAsyncCommand(
            NavigateParentAsync,
            () => !IsBusy && GetParent() is not null,
            preventReentrancy: false
        );
        NavigateParentCommand = navigateParentCommand;
        navigatePreviousCommand = new WorkspaceAsyncCommand(
            NavigatePreviousAsync,
            () => !IsBusy && GetSibling(-1) is not null,
            preventReentrancy: false
        );
        NavigatePreviousCommand = navigatePreviousCommand;
        navigateNextCommand = new WorkspaceAsyncCommand(
            NavigateNextAsync,
            () => !IsBusy && GetSibling(1) is not null,
            preventReentrancy: false
        );
        NavigateNextCommand = navigateNextCommand;
        auditAllCommand = new WorkspaceAsyncCommand(AuditAllAsync, CanAuditAll, preventReentrancy: false);
        AuditAllCommand = auditAllCommand;
        cancelAuditCommand = new WorkspaceAsyncCommand(CancelAuditAsync, () => IsAuditing, preventReentrancy: false);
        CancelAuditCommand = cancelAuditCommand;
        ApplySessionSnapshot(session.Current);
        BeginNewSearchConfiguration(resetExplicitDate: true);
        UpdateDisplay();
    }

    public IReadOnlyList<string> MassCodes { get; } = ["a", "b", "c", "d", "e", "f", "g", "h"];

    public GalaxySearchViewModel Galaxy { get; } = new(new GalaxySearch());

    public bool CanPrepareGalaxySurvey => !IsActive && !IsBusy;

    public bool PrepareGalaxySurvey(GalaxySearchHit hit)
    {
        if (
            !CanPrepareGalaxySurvey
            || !SelectSystemSuggestion(new SystemNameSuggestion(hit.Name, hit.SystemAddress, "PEGE"))
        )
        {
            return false;
        }
        LowMassCode = hit.MassCode.ToString();
        return true;
    }

    public string TopBoxelText
    {
        get => topBoxelText;
        set
        {
            if (SetField(ref topBoxelText, value))
            {
                if (!suppressOptionPersistence)
                {
                    BeginNewSearchConfiguration();
                }
                if (!string.Equals(value?.Trim(), selectedSystemName, StringComparison.OrdinalIgnoreCase))
                {
                    selectedSystemName = null;
                    selectedSystemAddress = 0;
                }

                UpdateSearchSize();
                activateCommand.Refresh();
                ScheduleSystemSuggestions(value);
            }
        }
    }

    public IReadOnlyList<SystemNameSuggestion> SystemNameSuggestions
    {
        get => systemNameSuggestions;
        private set
        {
            if (SetField(ref systemNameSuggestions, value))
            {
                OnPropertyChanged(nameof(HasSystemNameSuggestions));
            }
        }
    }

    public bool HasSystemNameSuggestions => SystemNameSuggestions.Count > 0;

    public bool IsSearchingSystemSuggestions
    {
        get => isSearchingSystemSuggestions;
        private set => SetField(ref isSearchingSystemSuggestions, value);
    }

    public string SystemSuggestionStatus
    {
        get => systemSuggestionStatus;
        private set => SetField(ref systemSuggestionStatus, value);
    }

    public int SelectedSystemSuggestionIndex
    {
        get => selectedSystemSuggestionIndex;
        set => SetField(ref selectedSystemSuggestionIndex, value);
    }

    public string LowMassCode
    {
        get => lowMassCode;
        set
        {
            if (SetField(ref lowMassCode, value))
            {
                if (!suppressOptionPersistence)
                {
                    BeginNewSearchConfiguration();
                }
                UpdateSearchSize();
            }
        }
    }

    public DateTimeOffset StartedOn
    {
        get => startedOn;
        set
        {
            if (SetField(ref startedOn, value))
            {
                if (!suppressOptionPersistence)
                {
                    searchStartDateOrigin = SearchStartDateOrigin.Explicit;
                }
                UpdateCompletionRules();
            }
        }
    }

    public bool SkipAlreadyVisited
    {
        get => skipAlreadyVisited;
        set
        {
            if (SetField(ref skipAlreadyVisited, value))
            {
                UpdateCompletionRules();
            }
        }
    }

    public bool SkipKnownToSpansh
    {
        get => skipKnownToSpansh;
        set
        {
            if (SetField(ref skipKnownToSpansh, value))
            {
                UpdateCompletionRules();
            }
        }
    }

    public bool CompleteOnFssAllBodies
    {
        get => completeOnFssAllBodies;
        set
        {
            if (SetField(ref completeOnFssAllBodies, value))
            {
                UpdateCompletionRules();
            }
        }
    }

    private void UpdateCompletionRules()
    {
        if (
            suppressOptionPersistence
            || isSwitchingProfile
            || hasSearchTopologyDraft
            || (isNewSearchConfiguration && !searchState.IsActive)
            || searchState.TopBoxel is null
        )
        {
            return;
        }

        isNewSearchConfiguration = false;
        pendingCompletionRules = new SetBoxelCompletionRules(
            StartedOn,
            SkipAlreadyVisited,
            SkipKnownToSpansh,
            CompleteOnFssAllBodies ? BoxelCompletionMode.FssAllBodies : BoxelCompletionMode.EnterSystem
        );
        RunSessionAction(pendingCompletionRules);
    }

    private void BeginNewSearchConfiguration(bool resetExplicitDate = false)
    {
        isNewSearchConfiguration = true;
        hasSearchTopologyDraft = !resetExplicitDate;
        if (
            resetExplicitDate
            || searchStartDateOrigin is SearchStartDateOrigin.ExplicitActivated or SearchStartDateOrigin.Resumed
        )
        {
            searchStartDateOrigin = SearchStartDateOrigin.Default;
        }
        RefreshDefaultSearchStartDate();
    }

    public void RefreshDefaultSearchStartDate()
    {
        if (searchStartDateOrigin == SearchStartDateOrigin.Default)
        {
            isNewSearchConfiguration = true;
            SetField(ref startedOn, GetCurrentLocalDate(), nameof(StartedOn));
        }
    }

    private enum SearchStartDateOrigin
    {
        Default,
        Explicit,
        ExplicitActivated,
        Resumed,
    }

    private DateTimeOffset GetCurrentLocalDate()
    {
        DateTime today = timeProvider.GetLocalNow().Date;
        return new DateTimeOffset(today, timeProvider.LocalTimeZone.GetUtcOffset(today));
    }

    public bool AutoCopy
    {
        get =>
            searchState.TopBoxel is not null && pendingOptionUpdate.IsCompleted
                ? session.Current.Search.AutoCopy
                : autoCopy;
        set
        {
            if (AutoCopy == value || suppressOptionPersistence)
            {
                return;
            }

            autoCopy = value;
            // Queue persistence before notifying bindings so the getter exposes the accepted value.
            if (searchState.TopBoxel is not null)
            {
                RunSessionAction(new SetBoxelAutoCopy(value));
            }
            OnPropertyChanged(nameof(AutoCopy));
            RaiseOverlayProperties();
        }
    }

    public bool SortDescending
    {
        get => sortDescending;
        set
        {
            if (SortDescending == value || suppressOptionPersistence)
            {
                return;
            }

            SetField(ref sortDescending, value);
            showNextSystemPageOnUpdate = true;
            NextSystem = GetPresentedNextSystem() ?? Unavailable;
            UpdateSystemRows();
            if (searchState.TopBoxel is null)
            {
                return;
            }

            RunSessionAction(new SetBoxelSortDirection(value));
        }
    }

    public bool ShowOnlyDeferred
    {
        get => showOnlyDeferred;
        set
        {
            if (!SetField(ref showOnlyDeferred, value))
            {
                return;
            }

            systemPageIndex = 0;
            showNextSystemPageOnUpdate = !value;
            UpdateSystemRows();
        }
    }

    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (!SetField(ref isBusy, value))
            {
                return;
            }

            OnPropertyChanged(nameof(RefreshButtonText));
            OnPropertyChanged(nameof(CanPrepareGalaxySurvey));
            RaiseCommandStates();
        }
    }

    public bool IsAuditing
    {
        get => isAuditing;
        private set
        {
            if (!SetField(ref isAuditing, value))
            {
                return;
            }

            OnPropertyChanged(nameof(RefreshButtonText));
            OnPropertyChanged(nameof(AuditButtonText));
            RaiseCommandStates();
        }
    }

    public bool ConfirmLargeAudit
    {
        get => confirmLargeAudit;
        set
        {
            if (SetField(ref confirmLargeAudit, value))
            {
                auditAllCommand.Refresh();
            }
        }
    }

    public bool IsActive => searchState.IsActive;

    public BoxelSurveyStatsCoordinator? SurveyStats => surveyStats;

    internal IBoxelSearchSession Session => session;

    public IReadOnlyList<string> SearchPrefixes => searchPrefixes;

    public char SearchLowMassCode => searchState.LowMassCode;

    public string? TopBoxelPrefix => searchState.TopBoxel?.Prefix;

    public string? CurrentBoxelPrefix => searchState.CurrentBoxel?.Prefix;

    public int CurrentExpectedSystemCount => searchState.CurrentCount;

    public string StatsGlanceText
    {
        get => statsGlanceText;
        private set
        {
            if (SetField(ref statsGlanceText, value))
            {
                OnPropertyChanged(nameof(HasStatsGlance));
            }
        }
    }

    public bool HasStatsGlance => !string.IsNullOrWhiteSpace(StatsGlanceText);

    public BoxelSearchNotificationState CreateNotificationState()
    {
        return new BoxelSearchNotificationState(
            searchState.IsActive,
            searchState.CompletionMode,
            searchState.CompletedSystemCount,
            Math.Max(searchState.CurrentCount, searchState.Systems.Count),
            searchState.CurrentSystemsComplete,
            searchState.NextSystem
        );
    }

    public bool ShouldShowGalaxyMapOverlay => IsGalaxyMapOpen && searchState.IsActive;

    private bool IsGalaxyMapOpen =>
        OverlayGameModeResolver.Resolve(status, musicTrack: musicTrack) == OverlayGameMode.GalaxyMap;

    public string? NextSystemForInput => searchState.NextSystem;

    public bool ShouldPasteNextSystem =>
        ShouldShowGalaxyMapOverlay && !AutoCopy && searchState.NextSystem is not null && IsCurrentSystemInsideSearch();

    public string DestinationStatus
    {
        get => destinationStatus;
        private set => SetField(ref destinationStatus, value);
    }

    public bool IsDestinationValid
    {
        get => isDestinationValid;
        private set => SetField(ref isDestinationValid, value);
    }

    public string NextSystemClipboardStatus =>
        string.Equals(lastCopiedSystemName, GetPresentedNextSystem(), StringComparison.Ordinal)
            ? "NEXT SEARCH COPIED"
            : AutoCopy switch
            {
                true => "AUTO-COPY READY",
                false => "MANUAL COPY",
            };

    public bool RequiresManualCopy =>
        !AutoCopy && !string.Equals(lastCopiedSystemName, GetPresentedNextSystem(), StringComparison.Ordinal);

    public bool IsCurrentEmpty => searchState.CurrentIsEmpty;

    public string StatusLabel => searchState.IsActive ? "ACTIVE" : "INACTIVE";

    public string RefreshButtonText => IsBusy && !IsAuditing ? "Refreshing\u2026" : "Refresh boxel";

    public string AuditButtonText => IsAuditing ? "Auditing\u2026" : "Audit all boxels";

    public bool ShowLargeAuditConfirmation => searchState.TotalBoxelCount > LargeAuditConfirmationThreshold;

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public string CurrentBoxelName
    {
        get => currentBoxelName;
        private set => SetField(ref currentBoxelName, value);
    }

    public string CurrentBoxelDescription
    {
        get => currentBoxelDescription;
        private set => SetField(ref currentBoxelDescription, value);
    }

    public string NextSystem
    {
        get => nextSystem;
        private set => SetField(ref nextSystem, value);
    }

    /// <summary>PEGE finds the last system, so commanders have to choose to change it themselves.</summary>
    public bool SetLastSystemManually
    {
        get => setLastSystemManually;
        set
        {
            if (SetField(ref setLastSystemManually, value) && !value)
            {
                RestoreLastSystemAvailable();
            }
        }
    }

    public string LastSystemAvailable
    {
        get => lastSystemAvailable;
        set
        {
            if (SetField(ref lastSystemAvailable, value))
            {
                SetLastSystemAvailableEditState(true);
            }
        }
    }

    public bool HasLastSystemAvailableError =>
        hasUnappliedLastSystemAvailableEdit
        && (
            !TryParseLastSystemAvailable(LastSystemAvailable, out int parsed)
            || parsed < searchState.CurrentMaximumSystemNumber
        );

    public string LastSystemAvailableValidationMessage => GetLastSystemAvailableValidationMessage();

    public string SystemProgress
    {
        get => systemProgress;
        private set => SetField(ref systemProgress, value);
    }

    public string BoxelProgress
    {
        get => boxelProgress;
        private set => SetField(ref boxelProgress, value);
    }

    public string SearchSize
    {
        get => searchSize;
        private set => SetField(ref searchSize, value);
    }

    public string CurrentSystemName
    {
        get => currentSystemName;
        private set => SetField(ref currentSystemName, value);
    }

    public bool HasCurrentSystemAddress => currentSystemAddress is > 0;

    public long? CurrentSystemAddress => currentSystemAddress;

    public string CurrentSystemAddressText => SystemAddressFormatter.Format(currentSystemAddress);

    public IReadOnlyList<BoxelSystemRowViewModel> Systems
    {
        get => systems;
        private set
        {
            if (SetField(ref systems, value))
            {
                OnPropertyChanged(nameof(HasSystems));
            }
        }
    }

    public bool HasSystems => Systems.Count > 0;

    public string SystemListNote
    {
        get => systemListNote;
        private set => SetField(ref systemListNote, value);
    }

    public string SystemPageText
    {
        get => systemPageText;
        private set => SetField(ref systemPageText, value);
    }

    public int SystemPageNumber => systemPageIndex + 1;

    public int SystemPageCount => Math.Max(1, (orderedSystemNumbers.Length + SystemsPerPage - 1) / SystemsPerPage);

    public IReadOnlyList<int> SystemPageNumbers
    {
        get => systemPageNumbers;
        private set => SetField(ref systemPageNumbers, value);
    }

    public int SelectedSystemPageIndex
    {
        get => systemPageIndex;
        set
        {
            if (value < 0 || value >= SystemPageCount || value == systemPageIndex)
            {
                return;
            }

            systemPageIndex = value;
            UpdateSystemRows();
        }
    }

    public double SystemPagePickerWidth =>
        Math.Max(120, 64 + (SystemPageCount.ToString(CultureInfo.CurrentCulture).Length * 12));

    public string AuditDescription
    {
        get => auditDescription;
        private set => SetField(ref auditDescription, value);
    }

    public string AuditProgress
    {
        get => auditProgress;
        private set => SetField(ref auditProgress, value);
    }

    public int AuditProcessed
    {
        get => auditProcessed;
        private set => SetField(ref auditProcessed, value);
    }

    public int AuditTotal
    {
        get => auditTotal;
        private set => SetField(ref auditTotal, value);
    }

    public IReadOnlyList<BoxelNavigationOptionViewModel> ChildBoxels
    {
        get => childBoxels;
        private set
        {
            if (NavigationListsMatch(childBoxels, value))
            {
                return;
            }

            childBoxels = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasChildBoxels));
        }
    }

    public bool HasChildBoxels => ChildBoxels.Count > 0;

    public IReadOnlyList<BoxelNavigationOptionViewModel> BreadcrumbBoxels => breadcrumbBoxels;

    public BoxelNavigationOptionViewModel? CurrentHierarchyBoxel
    {
        get => currentHierarchyBoxel;
        private set => SetField(ref currentHierarchyBoxel, value);
    }

    public BoxelNavigationOptionViewModel? ParentBoxel
    {
        get => parentBoxel;
        private set => SetField(ref parentBoxel, value);
    }

    public BoxelNavigationOptionViewModel? PreviousSiblingBoxel
    {
        get => previousSiblingBoxel;
        private set => SetField(ref previousSiblingBoxel, value);
    }

    public BoxelNavigationOptionViewModel? NextSiblingBoxel
    {
        get => nextSiblingBoxel;
        private set => SetField(ref nextSiblingBoxel, value);
    }

    public string CurrentHierarchyBoxelLabel => CurrentHierarchyBoxel?.Label ?? string.Empty;

    public string CurrentHierarchyBoxelProgressLabel => CurrentHierarchyBoxel?.ProgressLabel ?? string.Empty;

    public string ParentBoxelLabel => ParentBoxel?.Label ?? string.Empty;

    public string PreviousSiblingBoxelLabel => PreviousSiblingBoxel?.Label ?? string.Empty;

    public string NextSiblingBoxelLabel => NextSiblingBoxel?.Label ?? string.Empty;

    public string SiblingPosition
    {
        get => siblingPosition;
        private set => SetField(ref siblingPosition, value);
    }

    public bool CanNavigateSearchTree => searchState.IsActive && searchState.TotalBoxelCount > 1;

    public bool CanNavigateParent => GetParent() is not null;

    public bool CanNavigatePreviousSibling => GetSibling(-1) is not null;

    public bool CanNavigateNextSibling => GetSibling(1) is not null;

    public ICommand ActivateCommand { get; }

    public ICommand DisableCommand { get; }

    public ICommand RefreshCommand { get; }

    public ICommand CopyNextCommand { get; }

    public ICommand MarkNextEmptyCommand { get; }

    public ICommand ApplyLastSystemAvailableCommand { get; }

    public ICommand NextJumpPageCommand { get; }

    public ICommand PreviousSystemPageCommand { get; }

    public ICommand NextSystemPageCommand { get; }

    public ICommand NavigateParentCommand { get; }

    public ICommand NavigatePreviousCommand { get; }

    public ICommand NavigateNextCommand { get; }

    public ICommand AuditAllCommand { get; }

    public ICommand CancelAuditCommand { get; }

    public bool CanSaveProgress =>
        session.Current.Context.Profile is not null
        && searchState.TopBoxel is not null
        && searchState.SavedSearchFileName is null;

    public bool IsSavedToLibrary => searchState.SavedSearchFileName is not null;

    public string LibrarySaveButtonText => IsSavedToLibrary ? "Saved to Library" : "Save to Library";

    public string SuggestedSaveName => searchState.TopBoxel?.Name ?? TopBoxelText.Trim();

    public void MoveSystemSuggestionSelection(int offset)
    {
        if (SystemNameSuggestions.Count == 0 || offset == 0)
        {
            return;
        }

        SelectedSystemSuggestionIndex = Math.Clamp(
            SelectedSystemSuggestionIndex + offset,
            0,
            SystemNameSuggestions.Count - 1
        );
    }

    public bool SelectCurrentSystemSuggestion()
    {
        return SelectedSystemSuggestionIndex >= 0
            && SelectedSystemSuggestionIndex < SystemNameSuggestions.Count
            && SelectSystemSuggestion(SystemNameSuggestions[SelectedSystemSuggestionIndex]);
    }

    public bool SelectSystemSuggestion(SystemNameSuggestion? suggestion)
    {
        if (suggestion is null || suggestion.SystemAddress <= 0 || string.IsNullOrWhiteSpace(suggestion.Name))
        {
            return false;
        }

        CancelSystemSuggestions();
        selectedSystemName = suggestion.Name.Trim();
        selectedSystemAddress = suggestion.SystemAddress;
        if (TopBoxelText == selectedSystemName)
        {
            UpdateSearchSize();
        }
        else
        {
            TopBoxelText = selectedSystemName;
        }
        SystemNameSuggestions = [];
        SelectedSystemSuggestionIndex = -1;
        IsSearchingSystemSuggestions = false;
        SystemSuggestionStatus = $"Selected {selectedSystemName}.";
        return true;
    }

    public void DismissSystemSuggestions()
    {
        CancelSystemSuggestions();
        SystemNameSuggestions = [];
        SelectedSystemSuggestionIndex = -1;
        IsSearchingSystemSuggestions = false;
        SystemSuggestionStatus = string.Empty;
    }

    public async Task LoadProfileAsync(
        string profileFrontierId,
        string? profileCommanderName,
        bool profileIsOdyssey,
        BoxelSearchSnapshot snapshot
    )
    {
        isSwitchingProfile = true;
        try
        {
            BoxelSearchOutcome outcome = await SwitchSessionProfileAsync(
                new BoxelSearchProfile(profileFrontierId, profileCommanderName, profileIsOdyssey, snapshot)
            );
            ApplyOutcome(outcome);
            BeginNewSearchConfiguration(resetExplicitDate: true);
        }
        finally
        {
            isSwitchingProfile = false;
        }
    }

    public async Task SetProfileErrorAsync(string message)
    {
        isSwitchingProfile = true;
        try
        {
            await ClearSessionProfileAsync();
            ApplySessionSnapshot(session.Current);
            StatusMessage = message;
        }
        finally
        {
            isSwitchingProfile = false;
        }
    }

    public void ReportSaveProgressFailure(string message)
    {
        StatusMessage = "The boxel search could not be saved: " + message;
    }

    public async Task UpdateCurrentSystemAsync(
        string? systemName,
        GalacticCoordinate? position,
        long? systemAddress = null
    )
    {
        await ApplySessionUpdateAsync(
            new BoxelSearchUpdate
            {
                HasCurrentSystem = true,
                CurrentSystemName = systemName,
                CurrentPosition = position,
                CurrentSystemAddress = systemAddress,
            }
        );
        ApplySessionSnapshot(session.Current);
    }

    public async Task UpdateRouteAsync(NavRouteSnapshot? route)
    {
        await ApplySessionUpdateAsync(new BoxelSearchUpdate { HasRoute = true, Route = route });
        ApplySessionSnapshot(session.Current);
    }

    public async Task ApplyJournalEventsAsync(IEnumerable<JournalEventEnvelope> journalEvents)
    {
        ArgumentNullException.ThrowIfNull(journalEvents);
        await ApplySessionUpdateAsync(
            new BoxelSearchUpdate
            {
                JournalEvents = journalEvents as IReadOnlyList<JournalEventEnvelope> ?? journalEvents.ToArray(),
            }
        );
        ApplySessionSnapshot(session.Current);
    }

    public async Task UpdateStatusAsync(
        EliteStatus nextStatus,
        bool allowAutoCopy = true,
        string? nextMusicTrack = null
    )
    {
        ArgumentNullException.ThrowIfNull(nextStatus);
        BoxelSearchOutcome outcome = await ApplySessionUpdateAsync(
            new BoxelSearchUpdate
            {
                HasStatus = true,
                Status = nextStatus,
                MusicTrack = nextMusicTrack,
                IsGalaxyMapOpen =
                    OverlayGameModeResolver.Resolve(nextStatus, musicTrack: nextMusicTrack)
                    == OverlayGameMode.GalaxyMap,
                AllowAutoCopy = allowAutoCopy,
            }
        );
        ApplyOutcome(outcome);
    }

    public async Task ActivateAsync()
    {
        RefreshDefaultSearchStartDate();
        if (!TryParseBoxelInput(TopBoxelText, out BoxelAddress? topBoxel))
        {
            StatusMessage = "Enter a valid generated system or boxel name.";
            return;
        }

        char selectedMassCode = string.IsNullOrWhiteSpace(LowMassCode) ? '\0' : char.ToLowerInvariant(LowMassCode[0]);
        SetLastSystemAvailableEditState(false);
        isActivating = true;
        try
        {
            BoxelSearchOutcome outcome = await ExecuteSessionActionAsync(
                new ActivateBoxelSearch(
                    new BoxelSearchActivationRequest
                    {
                        TopBoxel = topBoxel,
                        LowMassCode = selectedMassCode,
                        StartedOn = StartedOn,
                        SkipAlreadyVisited = SkipAlreadyVisited,
                        SkipKnownToSpansh = SkipKnownToSpansh,
                        CompletionMode = CompleteOnFssAllBodies
                            ? BoxelCompletionMode.FssAllBodies
                            : BoxelCompletionMode.EnterSystem,
                        AutoCopy = AutoCopy,
                        SortDescending = SortDescending,
                    }
                )
            );

            if (outcome.Kind is not (BoxelSearchOutcomeKind.Rejected or BoxelSearchOutcomeKind.Cancelled))
            {
                isNewSearchConfiguration = false;
                hasSearchTopologyDraft = false;
                if (searchStartDateOrigin == SearchStartDateOrigin.Explicit)
                {
                    searchStartDateOrigin = SearchStartDateOrigin.ExplicitActivated;
                }
            }
            ApplySessionSnapshot(session.Current);
            SetField(ref lastSystemAvailable, FormatLastSystemAvailable(), nameof(LastSystemAvailable));
            ApplyOutcome(outcome);
        }
        finally
        {
            isActivating = false;
        }
    }

    public async Task DisableAsync()
    {
        SetLastSystemAvailableEditState(false);
        ApplyOutcome(await ExecuteSessionActionAsync(StopBoxelSearch.Instance));
        BeginNewSearchConfiguration(resetExplicitDate: true);
    }

    public async Task<SaveBoxelProgressResult> SaveProgressAsync(string? name = null, string? notes = null)
    {
        BoxelSearchOutcome outcome = await ExecuteSessionActionAsync(new SaveBoxelSearchToLibrary(name, notes));
        ApplyOutcome(outcome);
        return outcome.Code switch
        {
            BoxelSearchMessageCode.LibraryDetailsRequired => SaveBoxelProgressResult.RequiresDetails,
            BoxelSearchMessageCode.SearchSavedToLibrary or BoxelSearchMessageCode.SearchAlreadySavedToLibrary =>
                SaveBoxelProgressResult.Saved,
            BoxelSearchMessageCode.SearchNotConfigured => SaveBoxelProgressResult.Unavailable,
            _ => SaveBoxelProgressResult.Failed,
        };
    }

    public async Task<IReadOnlyList<SavedBoxelSearchCatalogEntry>> ListSavedSearchesAsync()
    {
        return (await GetSessionLibraryAsync()).Entries;
    }

    public async Task<SavedBoxelSearchDocument> RenameSavedSearchAsync(string fileName, string name)
    {
        return RequireSavedSearch(await ExecuteSessionActionAsync(new RenameSavedBoxelSearch(fileName, name)));
    }

    public async Task<SavedBoxelSearchDocument> SaveSavedSearchNotesAsync(string fileName, string? notes)
    {
        return RequireSavedSearch(await ExecuteSessionActionAsync(new UpdateSavedBoxelSearchNotes(fileName, notes)));
    }

    public async Task<SavedBoxelSearchDocument> SetSavedSearchFavoriteAsync(string fileName, bool isFavorite)
    {
        return RequireSavedSearch(
            await ExecuteSessionActionAsync(new SetSavedBoxelSearchFavorite(fileName, isFavorite))
        );
    }

    public async Task DeleteSavedSearchAsync(string fileName)
    {
        BoxelSearchOutcome outcome = await ExecuteSessionActionAsync(new DeleteSavedBoxelSearch(fileName));
        ApplyOutcome(outcome);
        ThrowForRejectedLibraryOutcome(outcome);
    }

    public async Task ResumeSavedSearchAsync(string fileName)
    {
        BoxelSearchOutcome outcome = await ExecuteSessionActionAsync(new ResumeSavedBoxelSearch(fileName));
        ApplyOutcome(outcome);
        ThrowForRejectedLibraryOutcome(outcome);
        isNewSearchConfiguration = false;
        hasSearchTopologyDraft = false;
        searchStartDateOrigin = SearchStartDateOrigin.Resumed;
        ApplySearchConfiguration(session.Current.Search.Persistence, force: true);
    }

    public async Task DisableAutoCopyForCompetingRouteAsync()
    {
        if (!AutoCopy)
        {
            return;
        }

        BoxelSearchOutcome outcome = await ExecuteSessionActionAsync(new SetBoxelAutoCopy(false));
        ApplyOutcome(outcome, competingAutoCopy: true);
    }

    public async Task RefreshCurrentAsync()
    {
        ApplyOutcome(await ExecuteSessionActionAsync(new RefreshCurrentBoxel()));
    }

    public async Task AuditAllAsync()
    {
        if (!CanAuditAll())
        {
            StatusMessage = GetAuditUnavailableStatus();
            return;
        }

        ApplyOutcome(await ExecuteSessionActionAsync(new AuditAllBoxels()));
    }

    private string GetAuditUnavailableStatus()
    {
        return ShowLargeAuditConfirmation && !ConfirmLargeAudit
            ? "Confirm the large network audit before starting it."
            : "Activate a boxel search before auditing its full area.";
    }

    public async Task CancelAuditAsync()
    {
        ApplyOutcome(await ExecuteSessionActionAsync(new CancelBoxelAudit()));
    }

    public void CancelPendingOperations()
    {
        Galaxy.Cancel();
        CancelSystemSuggestions();
        if (!sessionUnsubscribed)
        {
            session.Changed -= OnSessionChanged;
            sessionUnsubscribed = true;
        }

        if (surveyStatsUnsubscribed || surveyStats is null)
        {
            return;
        }

        surveyStats.Changed -= OnSurveyStatsChanged;
        surveyStatsUnsubscribed = true;
    }

    public void ReportStatisticsFailure(string message)
    {
        StatusMessage = "Could not open boxel statistics: " + message;
    }

    private void OnSessionChanged(object? sender, BoxelSearchSessionChangedEventArgs eventArgs)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplySessionSnapshot(eventArgs.Current, eventArgs.Previous);
            return;
        }

        Dispatcher.UIThread.Post(() => ApplySessionSnapshot(eventArgs.Current, eventArgs.Previous));
    }

    private void ApplySessionSnapshot(BoxelSearchSessionSnapshot snapshot, BoxelSearchSessionSnapshot? previous = null)
    {
        if (snapshot.Version <= appliedSessionVersion)
        {
            return;
        }

        appliedSessionVersion = snapshot.Version;
        long profileGeneration = snapshot.Context.Profile?.Generation ?? -1;
        bool profileChanged = profileGeneration != appliedProfileGeneration;
        if (profileChanged)
        {
            navigationOptions.Clear();
            appliedProfileGeneration = profileGeneration;
        }

        bool searchChanged = !ReferenceEquals(searchState, snapshot.Search);
        searchState = snapshot.Search;
        latestRoute = snapshot.Context.Route;
        status = snapshot.Context.Status;
        musicTrack = snapshot.Context.MusicTrack;
        lastDestination = snapshot.Context.Status?.Destination;
        lastCopiedSystemName = snapshot.Context.LastCopiedSystemName;
        currentPosition = snapshot.Context.CurrentPosition;
        Galaxy.UpdateLocation(snapshot.Context.CurrentSystemName, currentPosition, profileChanged);
        currentSystemAddress = snapshot.Context.CurrentSystemAddress;
        CurrentSystemName = string.IsNullOrWhiteSpace(snapshot.Context.CurrentSystemName)
            ? Unavailable
            : snapshot.Context.CurrentSystemName;
        OnPropertyChanged(nameof(HasCurrentSystemAddress));
        OnPropertyChanged(nameof(CurrentSystemAddress));
        OnPropertyChanged(nameof(CurrentSystemAddressText));

        if (searchChanged)
        {
            ApplySearchConfiguration(snapshot.Search.Persistence, force: profileChanged);
            UpdateDisplay();
        }
        else
        {
            UpdateSystemRows();
            RaiseOverlayProperties();
        }

        UpdateDestinationStatus();

        BoxelSearchActivitySnapshot activity = snapshot.Activity;
        IsAuditing = activity.Kind is BoxelSearchActivityKind.Auditing or BoxelSearchActivityKind.CancellingAudit;
        IsBusy = activity.Kind != BoxelSearchActivityKind.Idle;
        AuditProcessed = activity.Processed;
        AuditTotal = Math.Max(1, activity.Total);
        AuditProgress = activity.Kind switch
        {
            BoxelSearchActivityKind.Auditing =>
                $"Audited {activity.Processed:N0} of {activity.Total:N0}: {activity.Prefix}",
            BoxelSearchActivityKind.CancellingAudit => "Cancelling the full-area audit after the current request…",
            _ when activity.Total > 0 => $"Audited {activity.Processed:N0} of {activity.Total:N0} boxels.",
            _ => AuditProgress,
        };

        if (previous is not null && !previous.Health.IsHealthy && snapshot.Health.IsHealthy)
        {
            StatusMessage = "Boxel search synchronization restored.";
        }
    }

    private void ApplySearchConfiguration(BoxelSearchSnapshot snapshot, bool force = false)
    {
        suppressOptionPersistence = true;
        try
        {
            if (force || !isNewSearchConfiguration)
            {
                DismissSystemSuggestions();
                selectedSystemName = snapshot.TopBoxel?.Name;
                selectedSystemAddress = snapshot.TopBoxel?.SystemAddress > 0 ? snapshot.TopBoxel.SystemAddress : 0;
                TopBoxelText = selectedSystemName ?? string.Empty;
                LowMassCode = snapshot.LowMassCode.ToString();
                StartedOn =
                    pendingCompletionRules?.StartedOn
                    ?? (snapshot.StartedOn == DateTimeOffset.MinValue ? GetCurrentLocalDate() : snapshot.StartedOn);
                SkipAlreadyVisited = pendingCompletionRules?.SkipAlreadyVisited ?? snapshot.SkipAlreadyVisited;
                SkipKnownToSpansh = pendingCompletionRules?.SkipKnownToSpansh ?? snapshot.SkipKnownToSpansh;
                CompleteOnFssAllBodies =
                    (pendingCompletionRules?.CompletionMode ?? snapshot.CompletionMode)
                    == BoxelCompletionMode.FssAllBodies;
            }
            SetField(ref autoCopy, snapshot.AutoCopy, nameof(AutoCopy));
            SetField(ref sortDescending, snapshot.SortDescending, nameof(SortDescending));
        }
        finally
        {
            suppressOptionPersistence = false;
        }
    }

    private void ApplyOutcome(BoxelSearchOutcome outcome, bool competingAutoCopy = false)
    {
        ApplySessionSnapshot(session.Current);
        ApplyAuditOutcome(outcome);
        StatusMessage = GetOutcomeStatus(outcome, competingAutoCopy);
    }

    private void ApplyAuditOutcome(BoxelSearchOutcome outcome)
    {
        if (outcome.Code is not (BoxelSearchMessageCode.AuditCompleted or BoxelSearchMessageCode.AuditCancelled))
        {
            return;
        }

        AuditProcessed = outcome.Count;
        AuditTotal = Math.Max(1, outcome.Total);
        AuditProgress = GetAuditOutcomeStatus(outcome);
    }

    private string GetOutcomeStatus(BoxelSearchOutcome outcome, bool competingAutoCopy)
    {
        return outcome.Code switch
        {
            BoxelSearchMessageCode.SearchNotConfigured => "No boxel search is configured for this commander.",
            BoxelSearchMessageCode.SearchLoadedInactive => "Loaded the saved boxel search; it is currently disabled.",
            BoxelSearchMessageCode.ProfileLoaded => "Loaded the active boxel search.",
            BoxelSearchMessageCode.ProfileUnavailable => "Waiting for a commander profile.",
            BoxelSearchMessageCode.SearchInvalid => outcome.PrimaryValue
                ?? "The boxel search configuration is invalid.",
            BoxelSearchMessageCode.SearchStopped => "Boxel search disabled; its progress was retained.",
            BoxelSearchMessageCode.SearchSavedToLibrary => $"Saved boxel search as {outcome.PrimaryValue}.",
            BoxelSearchMessageCode.SearchAlreadySavedToLibrary => "This boxel search is already saved to the library.",
            BoxelSearchMessageCode.LibraryDetailsRequired => StatusMessage,
            BoxelSearchMessageCode.LibraryUnavailable => "The saved boxel search library is temporarily unavailable.",
            BoxelSearchMessageCode.SavedSearchResumed => $"Resumed saved boxel search {outcome.PrimaryValue}.",
            BoxelSearchMessageCode.RefreshCompleted when outcome.Warnings is { Count: > 0 } =>
                $"Refreshed {outcome.Count:N0} known systems with warnings.",
            BoxelSearchMessageCode.RefreshCompleted =>
                $"Refreshed {outcome.Count:N0} known systems in {outcome.PrimaryValue}.",
            BoxelSearchMessageCode.RefreshFailed => "The boxel refresh could not be completed.",
            BoxelSearchMessageCode.AuditCompleted when outcome.Warnings is { Count: > 0 } =>
                $"Audited all {outcome.Total:N0} boxels with {outcome.Warnings.Count:N0} warnings.",
            BoxelSearchMessageCode.AuditCompleted =>
                $"Audited all {outcome.Total:N0} boxels and saved the refreshed progress.",
            BoxelSearchMessageCode.AuditCancelled => GetAuditOutcomeStatus(outcome),
            BoxelSearchMessageCode.AuditFailed => "The full-area audit could not be completed.",
            BoxelSearchMessageCode.ExpectedSystemCountChanged => GetExpectedSystemCountStatus(outcome),
            BoxelSearchMessageCode.SystemCompleted => GetSystemCompletedStatus(outcome),
            BoxelSearchMessageCode.SystemReopened => GetSystemReopenedStatus(outcome),
            BoxelSearchMessageCode.SystemDeferred => GetSystemDeferredStatus(outcome),
            BoxelSearchMessageCode.SurveyStartChanged => GetSurveyStartStatus(outcome),
            BoxelSearchMessageCode.NextSystemMarkedEmpty => GetNextSystemMarkedEmptyStatus(outcome),
            BoxelSearchMessageCode.NextSystemCopied => GetNextSystemCopiedStatus(outcome),
            BoxelSearchMessageCode.ClipboardNotReady => "The desktop clipboard is not available.",
            BoxelSearchMessageCode.ClipboardFailed => "The next system could not be copied.",
            BoxelSearchMessageCode.AutoCopyChanged when competingAutoCopy =>
                "Boxel auto-copy was disabled because another Galaxy Map auto-copy setting was selected.",
            BoxelSearchMessageCode.SynchronizationDegraded =>
                "The boxel search changed for this session but could not be saved.",
            _ => StatusMessage,
        };
    }

    private static string GetAuditOutcomeStatus(BoxelSearchOutcome outcome)
    {
        return outcome.Code == BoxelSearchMessageCode.AuditCancelled
            ? $"Audit cancelled after {outcome.Count:N0} of {outcome.Total:N0} boxels; partial progress was saved."
            : $"Audited all {outcome.Total:N0} boxels and saved the refreshed progress.";
    }

    private static string GetExpectedSystemCountStatus(BoxelSearchOutcome outcome)
    {
        return outcome.Kind == BoxelSearchOutcomeKind.Rejected
            ? $"Last system available cannot be below recorded suffix {outcome.Count:N0}."
            : $"Last system available updated to {outcome.Count:N0}.";
    }

    private static string GetSystemCompletedStatus(BoxelSearchOutcome outcome)
    {
        return outcome.Kind == BoxelSearchOutcomeKind.Rejected
            ? outcome.PrimaryValue ?? "The system was not marked complete."
            : $"Marked {outcome.PrimaryValue} complete.";
    }

    private static string GetSystemReopenedStatus(BoxelSearchOutcome outcome)
    {
        return outcome.Kind == BoxelSearchOutcomeKind.Rejected
            ? outcome.PrimaryValue ?? "The system was not reopened."
            : $"Reopened {outcome.PrimaryValue}.";
    }

    private static string GetSystemDeferredStatus(BoxelSearchOutcome outcome)
    {
        return outcome.Kind == BoxelSearchOutcomeKind.Rejected
            ? outcome.PrimaryValue ?? "The system was not deferred."
            : $"Deferred {outcome.PrimaryValue}.";
    }

    private static string GetSurveyStartStatus(BoxelSearchOutcome outcome)
    {
        if (outcome.Kind == BoxelSearchOutcomeKind.Rejected)
        {
            return outcome.PrimaryValue ?? "The survey start point was not changed.";
        }

        return outcome.Count == 0
            ? $"Survey will start at {outcome.PrimaryValue}."
            : $"Survey will start at {outcome.PrimaryValue}; deferred {outcome.Count:N0} earlier systems.";
    }

    private static string GetNextSystemMarkedEmptyStatus(BoxelSearchOutcome outcome)
    {
        if (outcome.Kind == BoxelSearchOutcomeKind.Rejected)
        {
            return outcome.PrimaryValue ?? "The next incomplete system was not marked empty.";
        }

        return string.IsNullOrWhiteSpace(outcome.SecondaryValue)
            ? $"Marked {outcome.PrimaryValue} empty. No incomplete systems remain."
            : $"Marked {outcome.PrimaryValue} empty. Next incomplete system: {outcome.SecondaryValue}.";
    }

    private static string GetNextSystemCopiedStatus(BoxelSearchOutcome outcome)
    {
        return outcome.Kind == BoxelSearchOutcomeKind.Rejected
            ? "No next boxel system is available to copy."
            : $"Copied {outcome.PrimaryValue} to the clipboard.";
    }

    private void RunSessionAction(IBoxelSearchAction action)
    {
        if (isSwitchingProfile)
        {
            return;
        }
        pendingOptionUpdate = RunSessionActionAsync(pendingOptionUpdate, action);
    }

    private async Task<BoxelSearchOutcome> SwitchSessionProfileAsync(BoxelSearchProfile profile)
    {
        await pendingOptionUpdate;
        return await session.SwitchProfileAsync(profile, CancellationToken.None);
    }

    private async Task<BoxelSearchOutcome> ClearSessionProfileAsync()
    {
        await pendingOptionUpdate;
        return await session.ClearProfileAsync(cancellationToken: CancellationToken.None);
    }

    private async Task<BoxelSearchOutcome> ApplySessionUpdateAsync(BoxelSearchUpdate update)
    {
        await pendingOptionUpdate;
        return await session.ApplyAsync(update, CancellationToken.None);
    }

    private async Task<BoxelSearchOutcome> ExecuteSessionActionAsync(IBoxelSearchAction action)
    {
        await pendingOptionUpdate;
        return await session.ExecuteAsync(action, CancellationToken.None);
    }

    private Task<BoxelSearchLibrarySnapshot> GetSessionLibraryAsync()
    {
        return session.GetLibraryAsync(CancellationToken.None);
    }

    private async Task RunSessionActionAsync(Task precedingUpdate, IBoxelSearchAction action)
    {
        try
        {
            await precedingUpdate;
            ApplyOutcome(await session.ExecuteAsync(action, CancellationToken.None));
        }
        catch (ObjectDisposedException)
        {
            // The app-scoped session owns shutdown and drains accepted work.
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusMessage = "The boxel search option could not be saved: " + exception.Message;
        }
        finally
        {
            if (ReferenceEquals(action, pendingCompletionRules))
            {
                pendingCompletionRules = null;
            }
        }
    }

    private static SavedBoxelSearchDocument RequireSavedSearch(BoxelSearchOutcome outcome)
    {
        ThrowForRejectedLibraryOutcome(outcome);
        return outcome.SavedSearch
            ?? throw new InvalidOperationException("The library action did not return a saved search.");
    }

    private static void ThrowForRejectedLibraryOutcome(BoxelSearchOutcome outcome)
    {
        if (outcome.Kind == BoxelSearchOutcomeKind.Rejected)
        {
            throw new InvalidOperationException("The saved boxel search action could not be completed.");
        }
    }

    private void OnSurveyStatsChanged(object? sender, EventArgs eventArgs)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            UpdateStatsGlance();
            return;
        }

        Dispatcher.UIThread.Post(UpdateStatsGlance);
    }

    private void UpdateStatsGlance()
    {
        BoxelSurveyBoxelSnapshot? snapshot = surveyStats?.Current;
        if (snapshot is null || string.IsNullOrWhiteSpace(snapshot.Prefix))
        {
            StatsGlanceText = string.Empty;
            return;
        }

        string helium =
            snapshot.MinHeliumPercent is null && snapshot.MaxHeliumPercent is null
                ? Unavailable
                : string.Create(
                    CultureInfo.CurrentCulture,
                    $"HE {snapshot.MinHeliumPercent ?? snapshot.MaxHeliumPercent:0.#}–{snapshot.MaxHeliumPercent ?? snapshot.MinHeliumPercent:0.#}%"
                );
        string highestSuffix =
            snapshot.HighestRecordedSuffix?.ToString("N0", CultureInfo.CurrentCulture) ?? Unavailable;
        StatsGlanceText = string.Create(
            CultureInfo.CurrentCulture,
            $"{snapshot.Prefix}  ·  {snapshot.Visited:N0} recorded  ·  highest suffix {highestSuffix}  ·  {helium}"
        );
    }

    public async Task ApplyLastSystemAvailableAsync()
    {
        if (!TryParseLastSystemAvailable(LastSystemAvailable, out int parsedLastSystemAvailable))
        {
            StatusMessage = "Last system available must be a whole number from 0 to 99,999.";
            return;
        }

        if (parsedLastSystemAvailable < searchState.CurrentMaximumSystemNumber)
        {
            StatusMessage =
                $"Last system available cannot be below recorded suffix "
                + $"{searchState.CurrentMaximumSystemNumber:N0}.";
            return;
        }

        SetLastSystemAvailableEditState(false);
        showNextSystemPageOnUpdate = true;
        ApplyOutcome(await ExecuteSessionActionAsync(new SetExpectedSystemCount(parsedLastSystemAvailable + 1)));
    }

    public void RestoreLastSystemAvailable()
    {
        if (!hasUnappliedLastSystemAvailableEdit)
        {
            return;
        }

        SetField(ref lastSystemAvailable, FormatLastSystemAvailable(), nameof(LastSystemAvailable));
        SetLastSystemAvailableEditState(false);
    }

    public async Task MarkNextEmptyAsync()
    {
        await ExecuteSystemActionAsync(new MarkNextBoxelSystemEmpty());
    }

    public async Task CopyNextSystemAsync()
    {
        ApplyOutcome(await ExecuteSessionActionAsync(new CopyNextBoxelSystem()));
    }

    private async Task NavigateParentAsync()
    {
        BoxelAddress? parent = GetParent();
        if (parent is not null)
        {
            await NavigateAsync(parent);
        }
    }

    private async Task NavigatePreviousAsync()
    {
        BoxelAddress? sibling = GetSibling(-1);
        if (sibling is not null)
        {
            await NavigateAsync(sibling);
        }
    }

    private async Task NavigateNextAsync()
    {
        BoxelAddress? sibling = GetSibling(1);
        if (sibling is not null)
        {
            await NavigateAsync(sibling);
        }
    }

    private async Task NavigateAsync(BoxelAddress boxel)
    {
        showNextSystemPageOnUpdate = true;
        ApplyOutcome(await ExecuteSessionActionAsync(new NavigateToBoxel(boxel)));
    }

    private async Task CompleteSystemAsync(string systemName)
    {
        await ExecuteSystemActionAsync(new CompleteBoxelSystem(systemName));
    }

    private async Task ReopenSystemAsync(string systemName)
    {
        await ExecuteSystemActionAsync(new ReopenBoxelSystem(systemName));
    }

    private async Task DeferSystemAsync(string systemName)
    {
        await ExecuteSystemActionAsync(new DeferBoxelSystem(systemName));
    }

    private async Task StartAtSystemAsync(string systemName)
    {
        await ExecuteSystemActionAsync(new StartBoxelSurveyAt(systemName));
    }

    private async Task ExecuteSystemActionAsync(IBoxelSearchAction action)
    {
        showNextSystemPageOnUpdate = true;
        BoxelSearchOutcome outcome = await ExecuteSessionActionAsync(action);
        ApplyOutcome(outcome);
        if (
            outcome.Kind != BoxelSearchOutcomeKind.Rejected
            && searchState.AutoCopy
            && !string.IsNullOrWhiteSpace(searchState.NextSystem)
        )
        {
            ApplyOutcome(await ExecuteSessionActionAsync(new CopyNextBoxelSystem()));
        }
    }

    private BoxelAddress? GetParent()
    {
        if (
            searchState.TopBoxel is null
            || searchState.CurrentBoxel is null
            || string.Equals(searchState.TopBoxel.Prefix, searchState.CurrentBoxel.Prefix, StringComparison.Ordinal)
        )
        {
            return null;
        }

        BoxelAddress parent = searchState.CurrentBoxel.Parent;
        return searchState.TopBoxel.Contains(parent) ? parent : null;
    }

    private BoxelAddress? GetSibling(int offset)
    {
        if (
            searchState.TopBoxel is null
            || searchState.CurrentBoxel is null
            || string.Equals(searchState.TopBoxel.Prefix, searchState.CurrentBoxel.Prefix, StringComparison.Ordinal)
        )
        {
            return null;
        }

        IReadOnlyList<BoxelAddress> siblings = searchState.CurrentBoxel.Parent.Children;
        int index = siblings
            .ToList()
            .FindIndex(sibling =>
                string.Equals(sibling.Prefix, searchState.CurrentBoxel.Prefix, StringComparison.Ordinal)
            );
        int targetIndex = index + offset;
        return targetIndex >= 0 && targetIndex < siblings.Count ? siblings[targetIndex] : null;
    }

    private bool IsCurrentSystemInsideSearch()
    {
        return searchState.TopBoxel is not null
            && TryParseBoxelInput(CurrentSystemName, out BoxelAddress? currentSystem)
            && searchState.TopBoxel.Contains(currentSystem);
    }

    private bool CanActivate()
    {
        return !IsBusy
            && session.Current.Context.Profile is not null
            && !searchState.IsActive
            && !string.IsNullOrWhiteSpace(TopBoxelText);
    }

    private bool CanDisable()
    {
        return !IsBusy && session.Current.Context.Profile is not null && searchState.IsActive;
    }

    private bool CanUseActiveSearch()
    {
        return !IsBusy && session.Current.Context.Profile is not null && searchState.IsActive;
    }

    private int LastSuffix =>
        searchState switch
        {
            { PredictionComplete: null } => Math.Max(0, searchState.CurrentCount - 1),
            { Systems.Count: 0 } => -1,
            _ => searchState.CurrentMaximumSystemNumber,
        };

    private bool CanApplyLastSystemAvailable()
    {
        return CanUseActiveSearch()
            && TryParseLastSystemAvailable(LastSystemAvailable, out int parsedLastSystemAvailable)
            && parsedLastSystemAvailable >= searchState.CurrentMaximumSystemNumber
            && parsedLastSystemAvailable != LastSuffix;
    }

    private bool CanCopyNext()
    {
        return !IsBusy && searchState.IsActive && searchState.NextSystem is not null;
    }

    private bool CanAuditAll()
    {
        return !IsBusy
            && session.Current.Context.Profile is not null
            && searchState.IsActive
            && searchState.TopBoxel is not null
            && (!ShowLargeAuditConfirmation || ConfirmLargeAudit);
    }

    private void UpdateDisplay()
    {
        searchPrefixes = searchState.Boxels.Select(boxel => boxel.Prefix).ToArray();
        OnPropertyChanged(nameof(SearchPrefixes));
        OnPropertyChanged(nameof(CanSaveProgress));
        OnPropertyChanged(nameof(IsSavedToLibrary));
        OnPropertyChanged(nameof(LibrarySaveButtonText));
        OnPropertyChanged(nameof(SuggestedSaveName));
        CurrentBoxelName = searchState.CurrentBoxel?.Prefix ?? Unavailable;
        CurrentBoxelDescription = searchState.CurrentBoxel is null
            ? string.Empty
            : searchState.PredictionComplete switch
            {
                true => $"PEGE and observations · {searchState.Systems.Count:N0} targets",
                false => $"Partial PEGE prediction · at least {searchState.Systems.Count:N0} targets",
                null => $"Estimated range without PEGE · {searchState.CurrentBoxel.WithSystemNumber(0).Name} through "
                    + searchState.CurrentBoxel.WithSystemNumber(LastSuffix).Name,
            };
        NextSystem = GetPresentedNextSystem() ?? Unavailable;
        if (!hasUnappliedLastSystemAvailableEdit && !isActivating)
        {
            SetField(ref lastSystemAvailable, FormatLastSystemAvailable(), nameof(LastSystemAvailable));
        }
        SetLastSystemAvailableEditState(hasUnappliedLastSystemAvailableEdit);
        SystemProgress =
            $"{searchState.CompletedSystemCount:N0} of "
            + $"{Math.Max(searchState.CurrentCount, searchState.Systems.Count):N0} systems complete";
        BoxelProgress =
            $"{searchState.CompletedBoxelCount:N0} of " + $"{searchState.TotalBoxelCount:N0} boxels complete";
        AuditTotal = Math.Max(1, searchState.TotalBoxelCount);
        AuditDescription = searchState.IsActive
            ? $"Checks saved system history, the current NavRoute, empty-boxel records, "
                + $"and Spansh across all {searchState.TotalBoxelCount:N0} boxels. Network requests "
                + "run sequentially; cancellation keeps completed audit progress."
            : "Activate a boxel search to audit its full area.";
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(CanPrepareGalaxySurvey));
        RaiseOverlayProperties();
        OnPropertyChanged(nameof(IsCurrentEmpty));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(ShowLargeAuditConfirmation));
        OnPropertyChanged(nameof(CanNavigateSearchTree));
        OnPropertyChanged(nameof(CanNavigateParent));
        OnPropertyChanged(nameof(CanNavigatePreviousSibling));
        OnPropertyChanged(nameof(CanNavigateNextSibling));
        UpdateSystemRows();
        UpdateNavigation();
        RaiseCommandStates();
    }

    private void UpdateDestinationStatus()
    {
        BoxelAddress? destinationBoxel = null;
        NavRouteEntry? routeDestination = latestRoute?.Route.Count > 1 ? latestRoute.Route[^1] : null;
        if (routeDestination is not null)
        {
            destinationBoxel = routeDestination.ToBoxelObservation()?.Boxel;
        }
        else if (lastDestination is { Body: 0 } destination)
        {
            bool resolved =
                TryParseBoxelInput(destination.Name ?? string.Empty, out destinationBoxel)
                || (
                    destination.System > 0
                    && BoxelAddress.TryFromSystemAddress(
                        destination.System,
                        destination.Name ?? string.Empty,
                        out destinationBoxel
                    )
                );
            if (!resolved)
            {
                destinationBoxel = null;
            }
        }

        if (destinationBoxel is null)
        {
            DestinationStatus = "No generated-system destination selected";
            IsDestinationValid = false;
            return;
        }

        if (searchState.TopBoxel is null || !searchState.TopBoxel.Contains(destinationBoxel))
        {
            DestinationStatus = $"{destinationBoxel.Prefix} · outside search boxel";
            IsDestinationValid = false;
            return;
        }

        if (destinationBoxel.MassCode < searchState.LowMassCode)
        {
            DestinationStatus = $"{destinationBoxel.Prefix} · mass code too low";
            IsDestinationValid = false;
            return;
        }

        if (
            searchState.Systems.Any(system =>
                system.IsComplete && string.Equals(system.Boxel.Name, destinationBoxel.Name, StringComparison.Ordinal)
            )
        )
        {
            DestinationStatus = $"{destinationBoxel.Name} · already surveyed";
            IsDestinationValid = false;
            return;
        }

        DestinationStatus = $"{destinationBoxel.Name} · destination is valid";
        IsDestinationValid = true;
    }

    private void RaiseOverlayProperties()
    {
        OnPropertyChanged(nameof(ShouldShowGalaxyMapOverlay));
        OnPropertyChanged(nameof(NextSystemClipboardStatus));
        OnPropertyChanged(nameof(RequiresManualCopy));
    }

    private void UpdateSystemRows()
    {
        if (!searchState.IsActive || searchState.CurrentBoxel is null || searchState.CurrentIsEmpty)
        {
            systemPageIndex = 0;
            systemPagePrefix = searchState.IsActive ? searchState.CurrentBoxel?.Prefix : null;
            systemPageTarget = null;
            systemPageTargetIndex = null;
            showNextSystemPageOnUpdate = false;
            orderedSystemNumbers = [];
            systemNumberPositions = [];
            currentDeferredSystemCount = 0;
            SystemListNote = string.Empty;
            SystemPageText = "Page 1 of 1";
            Systems = [];
            RaiseSystemPageState();
            return;
        }

        var systemsByNumber = searchState.Systems.ToDictionary(system => system.Boxel.N2);
        int totalRowCount = Math.Max(1, GetSystemRowCount());
        (orderedSystemNumbers, currentDeferredSystemCount) = GetOrderedSystemNumbers(totalRowCount);
        systemNumberPositions =
            currentDeferredSystemCount == 0 && !searchState.PredictionComplete.HasValue
                ? []
                : orderedSystemNumbers
                    .Select((number, position) => (number, position))
                    .ToDictionary(entry => entry.number, entry => entry.position);
        int rowCount = orderedSystemNumbers.Length;
        string? presentedNextSystem = GetPresentedNextSystem();
        int nextSystemPageIndex = GetNextSystemPageIndex();
        bool nextSystemLocationChanged =
            !string.Equals(systemPageTarget, presentedNextSystem, StringComparison.Ordinal)
            || systemPageTargetIndex != nextSystemPageIndex;
        if (
            !ShowOnlyDeferred
            && (
                !string.Equals(systemPagePrefix, searchState.CurrentBoxel.Prefix, StringComparison.Ordinal)
                || showNextSystemPageOnUpdate
                || nextSystemLocationChanged
            )
        )
        {
            systemPageIndex = nextSystemPageIndex;
        }

        systemPagePrefix = searchState.CurrentBoxel.Prefix;
        systemPageTarget = presentedNextSystem;
        systemPageTargetIndex = nextSystemPageIndex;
        showNextSystemPageOnUpdate = false;
        int pageCount = Math.Max(1, (rowCount + SystemsPerPage - 1) / SystemsPerPage);
        systemPageIndex = Math.Clamp(systemPageIndex, 0, pageCount - 1);
        int pageOffset = systemPageIndex * SystemsPerPage;
        int rowsOnPage = Math.Min(SystemsPerPage, Math.Max(0, rowCount - pageOffset));
        int[] rowNumbers = orderedSystemNumbers.Skip(pageOffset).Take(rowsOnPage).ToArray();
        SystemListNote = FormatSystemListNote(totalRowCount, pageOffset, rowsOnPage, rowNumbers);
        SystemPageText = string.Create(CultureInfo.CurrentCulture, $"Page {systemPageIndex + 1:N0} of {pageCount:N0}");
        string? resolvedCurrentSystemName = TryParseBoxelInput(CurrentSystemName, out BoxelAddress? currentSystem)
            ? currentSystem?.Name
            : null;
        string? nextSystemName = presentedNextSystem;
        Systems = rowNumbers
            .Select(number =>
            {
                systemsByNumber.TryGetValue(number, out BoxelSystemState? system);
                BoxelAddress boxel = system?.Boxel ?? searchState.CurrentBoxel.WithSystemNumber(number);
                string distance =
                    system?.Position is { } position && currentPosition is { } from
                        ? $"{from.DistanceTo(position):N2} ly"
                        : Unavailable;
                bool isCurrent = string.Equals(resolvedCurrentSystemName, boxel.Name, StringComparison.Ordinal);
                return new BoxelSystemRowViewModel(
                    new BoxelSystemRowOptions
                    {
                        Name = boxel.Name,
                        IsComplete =
                            system?.IsComplete
                            ?? (
                                searchState.Persistence.CompletedSystems.Contains(
                                    boxel.GeneratedName,
                                    StringComparer.Ordinal
                                )
                                || searchState.Persistence.CompletedPrefixes.Contains(
                                    boxel.Prefix,
                                    StringComparer.Ordinal
                                )
                            ),
                        IsKnown = system is not null,
                        IsPredicted = system?.IsPredicted == true,
                        IsEmpty = searchState.EmptySystems.Contains(boxel.GeneratedName),
                        IsDeferred = searchState.IsSystemDeferred(boxel.Prefix, boxel.N2),
                        IsCurrent = isCurrent,
                        IsNextIncomplete = string.Equals(nextSystemName, boxel.Name, StringComparison.Ordinal),
                        Distance = distance,
                        VisitedAt = FormatDate(system?.VisitedAt),
                        SpanshUpdatedAt = FormatDate(system?.SpanshUpdatedAt),
                        Complete = () => CompleteSystemAsync(boxel.Name),
                        Reopen = () => ReopenSystemAsync(boxel.Name),
                        Defer = () => DeferSystemAsync(boxel.Name),
                        StartHere = () => StartAtSystemAsync(boxel.Name),
                    }
                );
            })
            .ToArray();
        RaiseSystemPageState();
    }

    private int GetSystemRowCount()
    {
        return searchState.CurrentBoxel is null || searchState.CurrentIsEmpty
            ? 0
            : Math.Max(searchState.CurrentCount, searchState.CurrentMaximumSystemNumber + 1);
    }

    private string? GetPresentedNextSystem()
    {
        return SortDescending ? searchState.NextSystemDescending : searchState.NextSystemAscending;
    }

    private (int[] Numbers, int DeferredCount) GetOrderedSystemNumbers(int rowCount)
    {
        IEnumerable<int> numbers = searchState.PredictionComplete.HasValue
            ? searchState.Systems.Select(system => system.Boxel.N2)
            : Enumerable.Range(0, rowCount);
        int[] ordered = (SortDescending ? numbers.Reverse() : numbers).ToArray();
        if (searchState.CurrentBoxel is null)
        {
            return (ordered, 0);
        }

        int[] deferredNumbers = ordered
            .Where(number => searchState.IsSystemDeferred(searchState.CurrentBoxel.Prefix, number))
            .ToArray();
        if (ShowOnlyDeferred)
        {
            return (deferredNumbers, deferredNumbers.Length);
        }

        HashSet<int> deferredSet = deferredNumbers.ToHashSet();
        int[] result = ordered.Where(number => !deferredSet.Contains(number)).Concat(deferredNumbers).ToArray();
        return (result, deferredNumbers.Length);
    }

    private string FormatSystemListNote(int totalRowCount, int pageOffset, int rowsOnPage, int[] rowNumbers)
    {
        if (rowsOnPage == 0)
        {
            return ShowOnlyDeferred ? "No deferred systems in this boxel." : "No systems are available in this boxel.";
        }

        int visibleTotal = orderedSystemNumbers.Length;
        int firstPosition = pageOffset + 1;
        int lastPosition = pageOffset + rowsOnPage;
        string suffixRange =
            rowNumbers.Length == 1
                ? $"suffix {rowNumbers[0]:N0}"
                : $"suffixes {rowNumbers[0]:N0}\u2013{rowNumbers[^1]:N0}";
        if (ShowOnlyDeferred)
        {
            return $"Showing deferred systems {firstPosition:N0}\u2013{lastPosition:N0} "
                + $"of {visibleTotal:N0} ({LocalizationCatalog.TranslateLabel(suffixRange)}).";
        }

        if (searchState.PredictionComplete.HasValue)
        {
            return $"Showing targets {firstPosition:N0}–{lastPosition:N0} of {visibleTotal:N0} ({LocalizationCatalog.TranslateLabel(suffixRange)}).";
        }

        if (currentDeferredSystemCount == 0)
        {
            return SortDescending
                ? $"Showing systems {rowNumbers[0]:N0}\u2013{rowNumbers[^1]:N0} "
                    + $"of {totalRowCount:N0} (descending)."
                : $"Showing systems {rowNumbers[0]:N0}\u2013{rowNumbers[^1]:N0} " + $"of {totalRowCount:N0}.";
        }

        string direction = SortDescending ? " Descending order is active." : string.Empty;
        return $"Showing systems {firstPosition:N0}\u2013{lastPosition:N0} "
            + $"of {totalRowCount:N0} ({LocalizationCatalog.TranslateLabel(suffixRange)}). Deferred systems are grouped last."
            + LocalizationCatalog.TranslateLabel(direction);
    }

    private int GetNextSystemPageIndex()
    {
        string? nextSystemName = GetPresentedNextSystem();
        if (searchState.CurrentBoxel is null || string.IsNullOrWhiteSpace(nextSystemName))
        {
            return 0;
        }

        BoxelSystemState? known = searchState.Systems.FirstOrDefault(system =>
            string.Equals(system.Boxel.Name, nextSystemName, StringComparison.Ordinal)
            || string.Equals(system.Boxel.GeneratedName, nextSystemName, StringComparison.Ordinal)
        );
        if (known is not null)
        {
            return GetSystemPageIndex(known.Boxel.N2);
        }

        return
            BoxelAddress.TryParse(nextSystemName, out BoxelAddress? next)
            && next is not null
            && string.Equals(next.Prefix, searchState.CurrentBoxel.Prefix, StringComparison.Ordinal)
            ? GetSystemPageIndex(next.N2)
            : 0;
    }

    private int GetSystemPageIndex(int systemNumber)
    {
        if (!searchState.PredictionComplete.HasValue && currentDeferredSystemCount == 0 && !ShowOnlyDeferred)
        {
            int rowCount = GetSystemRowCount();
            int calculatedPosition = SortDescending ? rowCount - systemNumber - 1 : systemNumber;
            return calculatedPosition >= 0 && calculatedPosition < rowCount ? calculatedPosition / SystemsPerPage : 0;
        }

        return systemNumberPositions.TryGetValue(systemNumber, out int cachedPosition)
            ? cachedPosition / SystemsPerPage
            : 0;
    }

    private string FormatLastSystemAvailable()
    {
        return searchState.PredictionComplete.HasValue && searchState.Systems.Count == 0
            ? string.Empty
            : LastSuffix.ToString(CultureInfo.CurrentCulture);
    }

    private static bool TryParseLastSystemAvailable(string? value, out int parsedLastSystemAvailable)
    {
        return int.TryParse(value, NumberStyles.None, CultureInfo.CurrentCulture, out parsedLastSystemAvailable)
            && parsedLastSystemAvailable <= MaximumLastSystemAvailable;
    }

    private string GetLastSystemAvailableValidationMessage()
    {
        if (!hasUnappliedLastSystemAvailableEdit)
        {
            return string.Empty;
        }

        if (!TryParseLastSystemAvailable(LastSystemAvailable, out int parsed))
        {
            return "Enter numbers only, from 0 to 99,999.";
        }

        return parsed < searchState.CurrentMaximumSystemNumber
            ? $"Enter {searchState.CurrentMaximumSystemNumber:N0} or higher; that suffix is already recorded."
            : string.Empty;
    }

    private void SetLastSystemAvailableEditState(bool hasUnappliedEdit)
    {
        hasUnappliedLastSystemAvailableEdit = hasUnappliedEdit;
        OnPropertyChanged(nameof(HasLastSystemAvailableError));
        OnPropertyChanged(nameof(LastSystemAvailableValidationMessage));
        applyLastSystemAvailableCommand.Refresh();
    }

    private Task ChangeSystemPageAsync(int offset)
    {
        systemPageIndex = Math.Clamp(systemPageIndex + offset, 0, SystemPageCount - 1);
        UpdateSystemRows();
        return Task.CompletedTask;
    }

    private bool CanShowNextJumpPage()
    {
        return !IsBusy
            && HasSystems
            && !ShowOnlyDeferred
            && !string.IsNullOrWhiteSpace(searchState.NextSystem)
            && systemPageIndex != GetNextSystemPageIndex();
    }

    private Task ShowNextJumpPageAsync()
    {
        systemPageIndex = Math.Clamp(GetNextSystemPageIndex(), 0, SystemPageCount - 1);
        UpdateSystemRows();
        return Task.CompletedTask;
    }

    private void RaiseSystemPageState()
    {
        if (SystemPageNumbers.Count != SystemPageCount)
        {
            SystemPageNumbers = Enumerable.Range(1, SystemPageCount).ToArray();
            OnPropertyChanged(nameof(SystemPagePickerWidth));
        }

        OnPropertyChanged(nameof(SystemPageNumber));
        OnPropertyChanged(nameof(SystemPageCount));
        OnPropertyChanged(nameof(SelectedSystemPageIndex));
        nextJumpPageCommand.Refresh();
        previousSystemPageCommand.Refresh();
        nextSystemPageCommand.Refresh();
    }

    private void UpdateNavigation()
    {
        if (searchState.TopBoxel is null || searchState.CurrentBoxel is null)
        {
            SetBreadcrumbBoxels([]);
            ChildBoxels = [];
            CurrentHierarchyBoxel = null;
            ParentBoxel = null;
            PreviousSiblingBoxel = null;
            NextSiblingBoxel = null;
            SiblingPosition = "Search root";
            RaiseNavigationBindings();
            return;
        }

        List<BoxelAddress> path = GetBreadcrumbPath(searchState.TopBoxel, searchState.CurrentBoxel);
        BoxelNavigationOptionViewModel[] breadcrumbs = path.Select(GetNavigationOption).ToArray();
        SetBreadcrumbBoxels(breadcrumbs);
        CurrentHierarchyBoxel = breadcrumbs[^1];
        ParentBoxel = breadcrumbs.Length > 1 ? breadcrumbs[^2] : null;

        BoxelAddress[] siblings = Array.Empty<BoxelAddress>();
        int siblingIndex = -1;
        if (ParentBoxel is not null)
        {
            siblings = searchState.CurrentBoxel.Parent.Children.ToArray();
            siblingIndex = Array.FindIndex(
                siblings,
                sibling => string.Equals(sibling.Prefix, searchState.CurrentBoxel.Prefix, StringComparison.Ordinal)
            );
        }

        PreviousSiblingBoxel = siblingIndex > 0 ? GetNavigationOption(siblings[siblingIndex - 1]) : null;
        NextSiblingBoxel =
            siblingIndex >= 0 && siblingIndex + 1 < siblings.Length
                ? GetNavigationOption(siblings[siblingIndex + 1])
                : null;
        SiblingPosition =
            siblingIndex >= 0 ? $"{siblingIndex + 1:N0} of {siblings.Length:N0} at this level" : "Search root";

        ChildBoxels =
            searchState.CurrentBoxel.MassCode > searchState.LowMassCode
                ? searchState.CurrentBoxel.Children.Select(GetNavigationOption).ToArray()
                : [];
        RaiseNavigationBindings();
    }

    private void RaiseNavigationBindings()
    {
        OnPropertyChanged(nameof(CurrentHierarchyBoxelLabel));
        OnPropertyChanged(nameof(CurrentHierarchyBoxelProgressLabel));
        OnPropertyChanged(nameof(ParentBoxelLabel));
        OnPropertyChanged(nameof(PreviousSiblingBoxelLabel));
        OnPropertyChanged(nameof(NextSiblingBoxelLabel));
    }

    private BoxelNavigationOptionViewModel GetNavigationOption(BoxelAddress boxel)
    {
        if (!navigationOptions.TryGetValue(boxel.Prefix, out BoxelNavigationOptionViewModel? option))
        {
            option = new BoxelNavigationOptionViewModel(boxel.Prefix, () => NavigateAsync(boxel));
            navigationOptions.Add(boxel.Prefix, option);
        }

        option.Update(
            searchState.GetProgress(boxel),
            string.Equals(searchState.CurrentBoxel?.Prefix, boxel.Prefix, StringComparison.Ordinal)
        );
        return option;
    }

    private static List<BoxelAddress> GetBreadcrumbPath(BoxelAddress topBoxel, BoxelAddress current)
    {
        if (!topBoxel.Contains(current))
        {
            return [topBoxel];
        }

        var path = new List<BoxelAddress> { current };
        BoxelAddress cursor = current;
        while (!string.Equals(cursor.Prefix, topBoxel.Prefix, StringComparison.Ordinal))
        {
            BoxelAddress parent = cursor.Parent;
            if (string.Equals(parent.Prefix, cursor.Prefix, StringComparison.Ordinal))
            {
                break;
            }

            cursor = parent;
            path.Add(parent);
        }

        path.Reverse();
        return path;
    }

    private void SetBreadcrumbBoxels(IReadOnlyList<BoxelNavigationOptionViewModel> next)
    {
        if (NavigationListsMatch(breadcrumbBoxels, next))
        {
            return;
        }

        breadcrumbBoxels = next;
        OnPropertyChanged(nameof(BreadcrumbBoxels));
    }

    private static bool NavigationListsMatch(
        IReadOnlyList<BoxelNavigationOptionViewModel> left,
        IReadOnlyList<BoxelNavigationOptionViewModel> right
    )
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            if (!ReferenceEquals(left[index], right[index]))
            {
                return false;
            }
        }

        return true;
    }

    private void UpdateSearchSize()
    {
        if (
            !TryParseBoxelInput(TopBoxelText, out BoxelAddress? boxel)
            || boxel is null
            || string.IsNullOrWhiteSpace(LowMassCode)
            || !BoxelAddress.IsValidMassCode(char.ToLowerInvariant(LowMassCode[0]))
            || char.ToLowerInvariant(LowMassCode[0]) > boxel.MassCode
        )
        {
            SearchSize = "Enter a valid generated system and lower mass code.";
            return;
        }

        int count = BoxelAddress.GetTotalChildCount(boxel.MassCode - char.ToLowerInvariant(LowMassCode[0]));
        SearchSize =
            $"{count:N0} boxel{(count == 1 ? string.Empty : "s")} "
            + $"from mass code {boxel.MassCode} through {LowMassCode}.";
    }

    private void ScheduleSystemSuggestions(string? value)
    {
        CancelSystemSuggestions();
        string query = value?.Trim() ?? string.Empty;
        if (
            systemNameSuggestionClient is null
            || query.Length < 3
            || string.Equals(query, selectedSystemName, StringComparison.OrdinalIgnoreCase)
        )
        {
            SystemNameSuggestions = [];
            SelectedSystemSuggestionIndex = -1;
            IsSearchingSystemSuggestions = false;
            SystemSuggestionStatus = query.Length is > 0 and < 3
                ? "Type at least 3 characters for system suggestions."
                : string.Empty;
            return;
        }

        var cancellation = new CancellationTokenSource();
        systemSuggestionCancellation = cancellation;
        _ = LoadSystemSuggestionsAsync(query, cancellation);
    }

    private async Task LoadSystemSuggestionsAsync(string query, CancellationTokenSource cancellation)
    {
        ISystemNameSuggestionClient? suggestionClient = systemNameSuggestionClient;
        if (suggestionClient is null)
        {
            return;
        }

        try
        {
            IsSearchingSystemSuggestions = true;
            SystemSuggestionStatus = "Searching for system suggestions…";
            await Task.Delay(systemSuggestionDelay, cancellation.Token);
            IReadOnlyList<SystemNameSuggestion> suggestions = await suggestionClient.SearchAsync(
                query,
                cancellation.Token
            );
            if (
                !ReferenceEquals(systemSuggestionCancellation, cancellation)
                || !string.Equals(TopBoxelText.Trim(), query, StringComparison.Ordinal)
            )
            {
                return;
            }

            SystemNameSuggestions = suggestions;
            SelectedSystemSuggestionIndex = suggestions.Count > 0 ? 0 : -1;
            SystemSuggestionStatus = BuildSystemSuggestionStatus(suggestions);
        }
        catch (OperationCanceledException)
        {
            // A newer input superseded this request.
        }
        catch (Exception exception)
            when (exception is HttpRequestException or InvalidDataException or System.Text.Json.JsonException)
        {
            if (ReferenceEquals(systemSuggestionCancellation, cancellation))
            {
                SystemNameSuggestions = [];
                SelectedSystemSuggestionIndex = -1;
                SystemSuggestionStatus =
                    "System suggestions are temporarily unavailable; you can still enter a system name manually.";
            }
        }
        finally
        {
            if (ReferenceEquals(systemSuggestionCancellation, cancellation))
            {
                systemSuggestionCancellation = null;
                IsSearchingSystemSuggestions = false;
            }

            cancellation.Dispose();
        }
    }

    private static string BuildSystemSuggestionStatus(IReadOnlyList<SystemNameSuggestion> suggestions)
    {
        if (suggestions.Count == 0)
        {
            return "No matching systems found.";
        }

        string pluralSuffix = suggestions.Count == 1 ? string.Empty : "s";
        return $"{suggestions.Count:N0} system suggestion{pluralSuffix} " + $"from {suggestions[0].Source}.";
    }

    private void CancelSystemSuggestions()
    {
        CancellationTokenSource? cancellation = systemSuggestionCancellation;
        systemSuggestionCancellation = null;
        cancellation?.Cancel();
    }

    private void RaiseCommandStates()
    {
        activateCommand.Refresh();
        disableCommand.Refresh();
        refreshCommand.Refresh();
        copyNextCommand.Refresh();
        markNextEmptyCommand.Refresh();
        applyLastSystemAvailableCommand.Refresh();
        nextJumpPageCommand.Refresh();
        navigateParentCommand.Refresh();
        navigatePreviousCommand.Refresh();
        navigateNextCommand.Refresh();
        previousSystemPageCommand.Refresh();
        nextSystemPageCommand.Refresh();
        auditAllCommand.Refresh();
        cancelAuditCommand.Refresh();
    }

    private bool TryParseBoxelInput(string? value, out BoxelAddress? boxel)
    {
        string? systemName = value?.Trim();
        string? normalized = systemName;
        if (normalized?.EndsWith('-') == true)
        {
            normalized += "0";
        }

        if (
            selectedSystemAddress > 0
            && string.Equals(systemName, selectedSystemName, StringComparison.OrdinalIgnoreCase)
        )
        {
            normalized = $"{normalized}|{selectedSystemAddress}";
        }

        if (BoxelAddress.TryParse(normalized, out boxel))
        {
            return true;
        }

        return knownSystems.TryResolve(systemName, out long systemAddress)
            && BoxelAddress.TryFromSystemAddress(systemAddress, systemName, out boxel);
    }

    private static string FormatDate(DateTimeOffset? value)
    {
        return value?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? Unavailable;
    }
}

public sealed class BoxelSystemRowViewModel
{
    private readonly Func<Task> complete;
    private readonly Func<Task> defer;
    private readonly Func<Task> reopen;
    private readonly Func<Task> startHere;

    public BoxelSystemRowViewModel(BoxelSystemRowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        complete = options.Complete;
        defer = options.Defer;
        reopen = options.Reopen;
        startHere = options.StartHere;
        Name = options.Name;
        IsComplete = options.IsComplete;
        IsKnown = options.IsKnown;
        IsEmpty = options.IsEmpty;
        IsDeferred = options.IsDeferred;
        IsCurrent = options.IsCurrent;
        IsNextIncomplete = options.IsNextIncomplete;
        Distance = options.Distance;
        VisitedAt = options.VisitedAt;
        SpanshUpdatedAt = options.SpanshUpdatedAt;
        if (options.IsDeferred)
        {
            Status = "DEFERRED";
        }
        else if (options.IsEmpty)
        {
            Status = "EMPTY";
        }
        else if (options.IsComplete)
        {
            Status = "COMPLETE";
        }
        else if (options.IsPredicted)
        {
            Status = "PREDICTED";
        }
        else if (options.IsKnown)
        {
            Status = "KNOWN";
        }
        else
        {
            Status = "UNKNOWN";
        }
        CompleteCommand = new WorkspaceAsyncCommand(
            CompleteAsync,
            () => options.IsKnown && !options.IsComplete && !options.IsEmpty,
            preventReentrancy: false
        );
        ReopenCommand = new WorkspaceAsyncCommand(
            ReopenAsync,
            () => options.IsComplete || options.IsEmpty || options.IsDeferred,
            preventReentrancy: false
        );
        DeferCommand = new WorkspaceAsyncCommand(
            DeferAsync,
            () => !options.IsComplete && !options.IsEmpty && !options.IsDeferred,
            preventReentrancy: false
        );
        StartHereCommand = new WorkspaceAsyncCommand(
            StartHereAsync,
            () => !options.IsComplete && !options.IsEmpty,
            preventReentrancy: false
        );
    }

    public string Name { get; }

    public bool IsComplete { get; }

    public bool IsKnown { get; }

    public bool IsEmpty { get; }

    public bool IsDeferred { get; }

    public bool IsCurrent { get; }

    public bool IsNextIncomplete { get; }

    public bool ShowNextIncompleteHighlight => IsNextIncomplete && !IsCurrent;

    public bool ShowCurrentNextHighlight => IsNextIncomplete && IsCurrent;

    public bool HasRowIndicator => IsCurrent || IsNextIncomplete;

    public string RowIndicator =>
        (IsCurrent, IsNextIncomplete) switch
        {
            (true, true) => "CURRENT SYSTEM · NEXT INCOMPLETE SYSTEM",
            (true, false) => "CURRENT SYSTEM",
            (false, true) => "NEXT INCOMPLETE SYSTEM",
            _ => string.Empty,
        };

    public string Distance { get; }

    public string VisitedAt { get; }

    public string SpanshUpdatedAt { get; }

    public string Status { get; }

    public ICommand CompleteCommand { get; }

    public ICommand ReopenCommand { get; }

    public ICommand DeferCommand { get; }

    public ICommand StartHereCommand { get; }

    internal Task CompleteAsync() => complete();

    internal Task DeferAsync() => defer();

    internal Task ReopenAsync() => reopen();

    internal Task StartHereAsync() => startHere();
}

public sealed class BoxelNavigationOptionViewModel : INotifyPropertyChanged
{
    private readonly Func<Task> navigate;
    private string progressLabel = "Not searched";
    private string statusLabel = "NOT STARTED";
    private bool isCurrent;

    public BoxelNavigationOptionViewModel(string label, Func<Task> navigate)
    {
        Label = label;
        this.navigate = navigate;
        NavigateCommand = new WorkspaceAsyncCommand(NavigateAsync, preventReentrancy: false);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Label { get; }

    public string ProgressLabel
    {
        get => progressLabel;
        private set => SetField(ref progressLabel, value);
    }

    public string StatusLabel
    {
        get => statusLabel;
        private set => SetField(ref statusLabel, value);
    }

    public bool IsCurrent
    {
        get => isCurrent;
        private set
        {
            if (SetField(ref isCurrent, value))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanNavigate)));
            }
        }
    }

    public bool CanNavigate => !IsCurrent;

    public ICommand NavigateCommand { get; }

    public Task NavigateAsync() => navigate();

    public void Update(BoxelProgress progress, bool current)
    {
        IsCurrent = current;
        if (progress.IsEmpty)
        {
            ProgressLabel = "Marked empty";
            StatusLabel = "EMPTY";
        }
        else if (progress.IsComplete)
        {
            ProgressLabel =
                $"{progress.ExpectedSystemCount:N0} of " + $"{progress.ExpectedSystemCount:N0} systems complete";
            StatusLabel = "COMPLETE";
        }
        else if (progress.ExpectedSystemCount <= 0)
        {
            ProgressLabel = "Not searched";
            StatusLabel = "NOT STARTED";
        }
        else
        {
            ProgressLabel =
                $"{progress.CompletedSystemCount:N0} of " + $"{progress.ExpectedSystemCount:N0} systems complete";
            StatusLabel = progress.CompletedSystemCount > 0 ? "IN PROGRESS" : "NOT STARTED";
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

public enum SaveBoxelProgressResult
{
    Unavailable,
    RequiresDetails,
    Saved,
    Failed,
}
