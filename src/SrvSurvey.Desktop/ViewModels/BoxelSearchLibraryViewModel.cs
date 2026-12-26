using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using SrvSurvey.Core.Search;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class BoxelSearchLibraryViewModel : WorkspaceObservable, IDisposable
{
    private readonly IBoxelSearchSession session;
    private readonly BoxelSurveyStatsCoordinator? surveyStats;
    private readonly SynchronizationContext? synchronizationContext;
    private readonly WorkspaceAsyncCommand refreshCommand;
    private readonly WorkspaceAsyncCommand openSelectedCommand;
    private readonly WorkspaceAsyncCommand confirmDeleteCommand;
    private readonly WorkspaceAsyncCommand saveRenameCommand;
    private readonly WorkspaceAsyncCommand saveNotesCommand;
    private readonly WorkspaceCommand requestDeleteCommand;
    private readonly WorkspaceCommand cancelDialogCommand;
    private readonly WorkspaceCommand sortNameCommand;
    private readonly WorkspaceCommand sortDateCommand;
    private readonly WorkspaceCommand sortModifiedCommand;
    private readonly WorkspaceCommand sortProgressCommand;
    private bool isBusy;
    private bool favoritesFirst = true;
    private bool isDeleteConfirmationVisible;
    private bool isRenameVisible;
    private bool isNotesVisible;
    private BoxelSearchLibraryItemViewModel? editingSearch;
    private string renameDraft = string.Empty;
    private string notesDraft = string.Empty;
    private string statusMessage = "Loading saved boxel searches…";
    private BoxelSearchLibrarySortColumn sortColumn = BoxelSearchLibrarySortColumn.Name;
    private bool sortAscending = true;
    private long observedLibraryRevision;
    private bool refreshPending;
    private bool disposed;
    private Task pendingRefresh = Task.CompletedTask;

    public BoxelSearchLibraryViewModel(IBoxelSearchSession session, BoxelSurveyStatsCoordinator? surveyStats = null)
    {
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        this.surveyStats = surveyStats;
        synchronizationContext = SynchronizationContext.Current;
        observedLibraryRevision = session.Current.LibraryRevision;
        session.Changed += OnSessionChanged;
        refreshCommand = new WorkspaceAsyncCommand(RefreshAsync, () => !IsBusy);
        openSelectedCommand = new WorkspaceAsyncCommand(
            OpenSelectedAsync,
            () => SelectedSearch is not null && !IsBusy && !IsDialogVisible
        );
        requestDeleteCommand = new WorkspaceCommand(
            RequestDelete,
            () => SelectedSearch is not null && !IsBusy && !IsDialogVisible
        );
        confirmDeleteCommand = new WorkspaceAsyncCommand(
            ConfirmDeleteAsync,
            () => SelectedSearch is not null && IsDeleteConfirmationVisible && !IsBusy
        );
        saveRenameCommand = new WorkspaceAsyncCommand(
            SaveRenameAsync,
            () => EditingSearch is not null && !string.IsNullOrWhiteSpace(RenameDraft) && IsRenameVisible && !IsBusy
        );
        saveNotesCommand = new WorkspaceAsyncCommand(
            SaveNotesAsync,
            () => EditingSearch is not null && IsNotesVisible && !IsBusy
        );
        cancelDialogCommand = new WorkspaceCommand(CloseDialogs, () => IsDialogVisible);
        sortNameCommand = new WorkspaceCommand(SortByName, () => !IsBusy);
        sortDateCommand = new WorkspaceCommand(SortByDate, () => !IsBusy);
        sortModifiedCommand = new WorkspaceCommand(SortByModified, () => !IsBusy);
        sortProgressCommand = new WorkspaceCommand(SortByProgress, () => !IsBusy);
    }

    public event EventHandler? SearchOpened;

    public event EventHandler<BoxelSurveyStatsFocusRequest>? StatisticsRequested;

    public ObservableCollection<BoxelSearchLibraryItemViewModel> Searches { get; } = [];

    public BoxelSearchLibraryItemViewModel? SelectedSearch => Searches.FirstOrDefault(search => search.IsSelected);

    public bool HasSearches => Searches.Count > 0;

    public bool HasSelection => SelectedSearch is not null;

    public string SelectionSummary => $"{Searches.Count:N0} saved search{(Searches.Count == 1 ? string.Empty : "es")}";

    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (SetField(ref isBusy, value))
            {
                RaiseState();
            }
        }
    }

    public bool FavoritesFirst
    {
        get => favoritesFirst;
        set
        {
            if (SetField(ref favoritesFirst, value))
            {
                Reorder();
            }
        }
    }

    public bool IsDeleteConfirmationVisible
    {
        get => isDeleteConfirmationVisible;
        private set => SetDialogField(ref isDeleteConfirmationVisible, value);
    }

    public bool IsRenameVisible
    {
        get => isRenameVisible;
        private set => SetDialogField(ref isRenameVisible, value);
    }

    public bool IsNotesVisible
    {
        get => isNotesVisible;
        private set => SetDialogField(ref isNotesVisible, value);
    }

    public bool IsDialogVisible => IsDeleteConfirmationVisible || IsRenameVisible || IsNotesVisible;

    public BoxelSearchLibraryItemViewModel? EditingSearch
    {
        get => editingSearch;
        private set
        {
            if (SetField(ref editingSearch, value))
            {
                OnPropertyChanged(nameof(EditingSearchName));
            }
        }
    }

    public string EditingSearchName => EditingSearch?.Name ?? string.Empty;

    public string RenameDraft
    {
        get => renameDraft;
        set
        {
            if (SetField(ref renameDraft, value))
            {
                saveRenameCommand.Refresh();
            }
        }
    }

    public string NotesDraft
    {
        get => notesDraft;
        set => SetField(ref notesDraft, value);
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public string DeleteConfirmationText =>
        SelectedSearch is { } selected
            ? $"Delete '{selected.Name}'? It will be moved to recovery storage."
            : "Delete the selected saved search?";

    public string NameSortIndicator => GetSortIndicator(BoxelSearchLibrarySortColumn.Name);

    public string DateSortIndicator => GetSortIndicator(BoxelSearchLibrarySortColumn.Created);

    public string ModifiedSortIndicator => GetSortIndicator(BoxelSearchLibrarySortColumn.Modified);

    public string ProgressSortIndicator => GetSortIndicator(BoxelSearchLibrarySortColumn.Progress);

    public ICommand RefreshCommand => refreshCommand;

    public ICommand OpenSelectedCommand => openSelectedCommand;

    public ICommand RequestDeleteCommand => requestDeleteCommand;

    public ICommand ConfirmDeleteCommand => confirmDeleteCommand;

    public ICommand SaveRenameCommand => saveRenameCommand;

    public ICommand SaveNotesCommand => saveNotesCommand;

    public ICommand CancelDialogCommand => cancelDialogCommand;

    public ICommand SortNameCommand => sortNameCommand;

    public ICommand SortDateCommand => sortDateCommand;

    public ICommand SortModifiedCommand => sortModifiedCommand;

    public ICommand SortProgressCommand => sortProgressCommand;

    public async Task RefreshAsync()
    {
        try
        {
            IsBusy = true;
            BoxelSearchLibrarySnapshot library = await session.GetLibraryAsync();
            observedLibraryRevision = library.Revision;
            IReadOnlyList<SavedBoxelSearchCatalogEntry> entries = library.Entries;
            string? selectedFileName = SelectedSearch?.FileName;
            HashSet<string> knownPrefixes =
                surveyStats?.Index.Select(entry => entry.Prefix).ToHashSet(StringComparer.Ordinal) ?? [];
            Searches.Clear();
            foreach (SavedBoxelSearchCatalogEntry saved in entries)
            {
                SavedBoxelSearchCatalogEntry entry = saved with
                {
                    MatchingPrefixes = BoxelAddress.GetSearchScope(
                        saved.Prefixes,
                        saved.TopBoxelPrefix,
                        saved.LowMassCode,
                        knownPrefixes
                    ),
                };
                var item = new BoxelSearchLibraryItemViewModel(
                    entry,
                    SelectOnly,
                    ToggleFavoriteAsync,
                    OpenRename,
                    OpenNotes,
                    OpenStatistics
                );
                item.SetCanOpenStatistics(entry.Prefixes.Any(knownPrefixes.Contains));
                item.SetSelected(string.Equals(entry.FileName, selectedFileName, StringComparison.Ordinal));
                Searches.Add(item);
            }

            Reorder();
            StatusMessage = GetLoadedSearchStatus(Searches.Count);
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            StatusMessage = "The saved boxel searches could not be loaded: " + exception.Message;
        }
        finally
        {
            IsBusy = false;
            RaiseState();
            if (refreshPending && !IsDialogVisible)
            {
                QueueRefresh();
            }
        }
    }

    private async Task OpenSelectedAsync()
    {
        if (SelectedSearch is not { } selected)
        {
            return;
        }

        try
        {
            IsBusy = true;
            ThrowForRejectedOutcome(await session.ExecuteAsync(new ResumeSavedBoxelSearch(selected.FileName)));
            AcceptLocalLibraryRevision();
            StatusMessage = $"Opened {selected.Name}.";
            SearchOpened?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            StatusMessage = "The saved boxel search could not be opened: " + exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ToggleFavoriteAsync(BoxelSearchLibraryItemViewModel search)
    {
        try
        {
            IsBusy = true;
            SavedBoxelSearchDocument saved = RequireSavedSearch(
                await session.ExecuteAsync(new SetSavedBoxelSearchFavorite(search.FileName, !search.IsFavorite))
            );
            AcceptLocalLibraryRevision();
            search.SetFavorite(saved.IsFavorite);
            search.SetUpdatedAt(saved.UpdatedAt);
            Reorder();
            StatusMessage = saved.IsFavorite
                ? $"Added {search.Name} to favorites."
                : $"Removed {search.Name} from favorites.";
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            StatusMessage = "The favorite could not be updated: " + exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OpenStatistics(BoxelSearchLibraryItemViewModel search)
    {
        if (!search.CanOpenStatistics)
        {
            return;
        }

        StatisticsRequested?.Invoke(this, new BoxelSurveyStatsFocusRequest(search.Prefixes, search.LowMassCode));
    }

    private void OpenRename(BoxelSearchLibraryItemViewModel search)
    {
        EditingSearch = search;
        RenameDraft = search.Name;
        IsRenameVisible = true;
    }

    private void OpenNotes(BoxelSearchLibraryItemViewModel search)
    {
        EditingSearch = search;
        NotesDraft = search.Notes ?? string.Empty;
        IsNotesVisible = true;
    }

    private async Task SaveRenameAsync()
    {
        if (EditingSearch is not { } search)
        {
            return;
        }

        try
        {
            IsBusy = true;
            SavedBoxelSearchDocument saved = RequireSavedSearch(
                await session.ExecuteAsync(new RenameSavedBoxelSearch(search.FileName, RenameDraft))
            );
            AcceptLocalLibraryRevision();
            search.SetName(saved.Name);
            search.SetUpdatedAt(saved.UpdatedAt);
            CloseDialogs();
            Reorder();
            StatusMessage = $"Renamed saved search to {saved.Name}.";
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            StatusMessage = "The saved search could not be renamed: " + exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SaveNotesAsync()
    {
        if (EditingSearch is not { } search)
        {
            return;
        }

        try
        {
            IsBusy = true;
            SavedBoxelSearchDocument saved = RequireSavedSearch(
                await session.ExecuteAsync(new UpdateSavedBoxelSearchNotes(search.FileName, NotesDraft))
            );
            AcceptLocalLibraryRevision();
            search.SetNotes(saved.Notes);
            search.SetUpdatedAt(saved.UpdatedAt);
            CloseDialogs();
            StatusMessage = $"Saved notes for {search.Name}.";
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            StatusMessage = "The notes could not be saved: " + exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RequestDelete()
    {
        OnPropertyChanged(nameof(DeleteConfirmationText));
        IsDeleteConfirmationVisible = true;
    }

    private async Task ConfirmDeleteAsync()
    {
        if (SelectedSearch is not { } selected)
        {
            return;
        }

        bool refreshAfterDelete = refreshPending;
        refreshPending = false;
        CloseDialogs();
        try
        {
            IsBusy = true;
            ThrowForRejectedOutcome(await session.ExecuteAsync(new DeleteSavedBoxelSearch(selected.FileName)));
            AcceptLocalLibraryRevision();
            Searches.Remove(selected);
            StatusMessage = $"Moved {selected.Name} to recovery storage.";
            RaiseState();
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            StatusMessage = "The saved search could not be deleted: " + exception.Message;
        }
        finally
        {
            IsBusy = false;
            if (refreshAfterDelete)
            {
                QueueRefresh();
            }
        }
    }

    private void SelectOnly(BoxelSearchLibraryItemViewModel selected)
    {
        if (selected.IsSelected)
        {
            foreach (
                BoxelSearchLibraryItemViewModel? search in Searches.Where(search => !ReferenceEquals(search, selected))
            )
            {
                search.SetSelected(false);
            }
        }

        RaiseState();
    }

    private void SortByName()
    {
        ApplySort(BoxelSearchLibrarySortColumn.Name, defaultAscending: true);
    }

    private void SortByDate()
    {
        ApplySort(BoxelSearchLibrarySortColumn.Created, defaultAscending: false);
    }

    private void SortByModified()
    {
        ApplySort(BoxelSearchLibrarySortColumn.Modified, defaultAscending: false);
    }

    private void SortByProgress()
    {
        ApplySort(BoxelSearchLibrarySortColumn.Progress, defaultAscending: false);
    }

    private void ApplySort(BoxelSearchLibrarySortColumn column, bool defaultAscending)
    {
        if (sortColumn == column)
        {
            sortAscending = !sortAscending;
        }
        else
        {
            sortColumn = column;
            sortAscending = defaultAscending;
        }

        OnPropertyChanged(nameof(NameSortIndicator));
        OnPropertyChanged(nameof(DateSortIndicator));
        OnPropertyChanged(nameof(ModifiedSortIndicator));
        OnPropertyChanged(nameof(ProgressSortIndicator));
        Reorder();
    }

    private string GetSortIndicator(BoxelSearchLibrarySortColumn column)
    {
        if (sortColumn != column)
        {
            return string.Empty;
        }

        return sortAscending ? "▲" : "▼";
    }

    private static string GetLoadedSearchStatus(int count)
    {
        if (count == 0)
        {
            return "No saved boxel searches yet.";
        }

        string pluralSuffix = count == 1 ? string.Empty : "es";
        return $"Loaded {count:N0} saved boxel search{pluralSuffix}.";
    }

    private void Reorder()
    {
        IEnumerable<BoxelSearchLibraryItemViewModel> source = Searches;
        IOrderedEnumerable<BoxelSearchLibraryItemViewModel>? favorites = null;
        if (FavoritesFirst)
        {
            favorites = source.OrderByDescending(search => search.IsFavorite);
        }

        Func<BoxelSearchLibraryItemViewModel, object> key = sortColumn switch
        {
            BoxelSearchLibrarySortColumn.Created => search => search.CreatedAt,
            BoxelSearchLibrarySortColumn.Modified => search => search.UpdatedAt,
            BoxelSearchLibrarySortColumn.Progress => search => search.ProgressFraction,
            _ => search => search.Name,
        };
        IOrderedEnumerable<BoxelSearchLibraryItemViewModel> ordered = sortAscending
            ? favorites?.ThenBy(key) ?? source.OrderBy(key)
            : favorites?.ThenByDescending(key) ?? source.OrderByDescending(key);
        BoxelSearchLibraryItemViewModel[] target = ordered
            .ThenBy(search => search.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        for (int index = 0; index < target.Length; index++)
        {
            int currentIndex = Searches.IndexOf(target[index]);
            if (currentIndex != index)
            {
                Searches.Move(currentIndex, index);
            }
        }

        RaiseState();
    }

    private void CloseDialogs()
    {
        IsDeleteConfirmationVisible = false;
        IsRenameVisible = false;
        IsNotesVisible = false;
        EditingSearch = null;
        RenameDraft = string.Empty;
        NotesDraft = string.Empty;
        if (refreshPending)
        {
            refreshPending = false;
            QueueRefresh();
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        session.Changed -= OnSessionChanged;
    }

    private void OnSessionChanged(object? sender, BoxelSearchSessionChangedEventArgs eventArgs)
    {
        if (disposed)
        {
            return;
        }

        if (synchronizationContext is null)
        {
            HandleLibraryRevision(eventArgs.Current.LibraryRevision);
            return;
        }

        synchronizationContext.Post(_ => HandleLibraryRevision(session.Current.LibraryRevision), null);
    }

    private void HandleLibraryRevision(long revision)
    {
        if (disposed || revision == observedLibraryRevision)
        {
            return;
        }

        observedLibraryRevision = revision;
        if (IsBusy || IsDialogVisible)
        {
            refreshPending = true;
            return;
        }

        QueueRefresh();
    }

    private void QueueRefresh()
    {
        if (!pendingRefresh.IsCompleted)
        {
            refreshPending = true;
            return;
        }

        pendingRefresh = RefreshAfterSessionChangeAsync();
    }

    private void AcceptLocalLibraryRevision()
    {
        observedLibraryRevision = session.Current.LibraryRevision;
        refreshPending = false;
    }

    private async Task RefreshAfterSessionChangeAsync()
    {
        try
        {
            do
            {
                refreshPending = false;
                await RefreshAsync();
            } while (refreshPending && !disposed && !IsDialogVisible);
        }
        catch (ObjectDisposedException) when (disposed)
        {
            // A library refresh may race the window closing.
        }
        catch (Exception exception)
        {
            StatusMessage = "The saved boxel searches could not be refreshed: " + exception.Message;
        }
    }

    private static SavedBoxelSearchDocument RequireSavedSearch(BoxelSearchOutcome outcome)
    {
        ThrowForRejectedOutcome(outcome);
        return outcome.SavedSearch
            ?? throw new InvalidOperationException("The library action did not return a saved search.");
    }

    private static void ThrowForRejectedOutcome(BoxelSearchOutcome outcome)
    {
        if (outcome.Kind == BoxelSearchOutcomeKind.Rejected)
        {
            throw new InvalidOperationException("The saved boxel search action could not be completed.");
        }
    }

    private void SetDialogField(ref bool field, bool value, [CallerMemberName] string? propertyName = null)
    {
        if (SetField(ref field, value, propertyName))
        {
            OnPropertyChanged(nameof(IsDialogVisible));
            RaiseCommands();
        }
    }

    private void RaiseState()
    {
        OnPropertyChanged(nameof(HasSearches));
        OnPropertyChanged(nameof(SelectedSearch));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(DeleteConfirmationText));
        RaiseCommands();
    }

    private void RaiseCommands()
    {
        refreshCommand.Refresh();
        openSelectedCommand.Refresh();
        requestDeleteCommand.Refresh();
        confirmDeleteCommand.Refresh();
        saveRenameCommand.Refresh();
        saveNotesCommand.Refresh();
        cancelDialogCommand.Refresh();
        sortNameCommand.Refresh();
        sortDateCommand.Refresh();
        sortModifiedCommand.Refresh();
        sortProgressCommand.Refresh();
        foreach (BoxelSearchLibraryItemViewModel search in Searches)
        {
            search.RaiseCanExecuteChanged();
        }
    }

    private static bool IsExpectedException(Exception exception)
    {
        return exception
            is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or InvalidOperationException
                or ArgumentException
                or System.Text.Json.JsonException;
    }
}

public sealed class BoxelSearchLibraryItemViewModel : WorkspaceObservable
{
    private readonly Action<BoxelSearchLibraryItemViewModel> selectionChanged;
    private bool isSelected;
    private string name;
    private string? notes;
    private bool isFavorite;
    private DateTimeOffset updatedAt;
    private bool canOpenStatistics;

    public BoxelSearchLibraryItemViewModel(
        SavedBoxelSearchCatalogEntry entry,
        Action<BoxelSearchLibraryItemViewModel> selectionChanged,
        Func<BoxelSearchLibraryItemViewModel, Task> toggleFavorite,
        Action<BoxelSearchLibraryItemViewModel> rename,
        Action<BoxelSearchLibraryItemViewModel> editNotes,
        Action<BoxelSearchLibraryItemViewModel>? openStatistics = null
    )
    {
        ArgumentNullException.ThrowIfNull(entry);
        this.selectionChanged = selectionChanged;
        name = entry.Name;
        notes = entry.Notes;
        isFavorite = entry.IsFavorite;
        CreatedAt = entry.CreatedAt;
        updatedAt = entry.UpdatedAt;
        CompletedSystems = entry.CompletedSystems;
        TotalSystems = entry.TotalSystems;
        HasUncountedBoxels = entry.HasUncountedBoxels;
        FileName = entry.FileName;
        FilePath = entry.FilePath;
        TopBoxelPrefix = entry.TopBoxelPrefix;
        LowMassCode = entry.LowMassCode;
        Prefixes = entry.Prefixes;
        ToggleFavoriteCommand = new WorkspaceAsyncCommand(() => toggleFavorite(this));
        RenameCommand = new WorkspaceCommand(() => rename(this));
        EditNotesCommand = new WorkspaceCommand(() => editNotes(this));
        OpenStatisticsCommand = new WorkspaceCommand(() => openStatistics?.Invoke(this), () => canOpenStatistics);
    }

    public bool IsSelected
    {
        get => isSelected;
        set
        {
            if (SetField(ref isSelected, value))
            {
                selectionChanged(this);
            }
        }
    }

    public string Name => name;

    public string? Notes => notes;

    public string NotesDisplay => string.IsNullOrWhiteSpace(Notes) ? LocalizationCatalog.Translate("No notes") : Notes;

    public bool IsFavorite => isFavorite;

    public string FavoriteGlyph => IsFavorite ? "★" : "☆";

    public DateTimeOffset CreatedAt { get; }

    public string CreatedAtText => CreatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public DateTimeOffset UpdatedAt => updatedAt;

    public string UpdatedAtText => UpdatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public int CompletedSystems { get; }

    public int TotalSystems { get; }

    public bool HasUncountedBoxels { get; }

    public double ProgressFraction => TotalSystems == 0 ? 0 : (double)CompletedSystems / TotalSystems;

    public string ProgressText =>
        HasUncountedBoxels
            ? $"{CompletedSystems:N0} of {TotalSystems:N0} known systems complete; audit for the full total"
            : $"{CompletedSystems:N0} of {TotalSystems:N0} systems complete";

    public string FileName { get; }

    public string FilePath { get; }

    public string? TopBoxelPrefix { get; }

    public char LowMassCode { get; }

    public IReadOnlyList<string> Prefixes { get; }

    public bool CanOpenStatistics => canOpenStatistics;

    public ICommand ToggleFavoriteCommand { get; }

    public ICommand RenameCommand { get; }

    public ICommand EditNotesCommand { get; }

    public ICommand OpenStatisticsCommand { get; }

    public void SetSelected(bool selected)
    {
        SetField(ref isSelected, selected, nameof(IsSelected));
    }

    public void SetFavorite(bool favorite)
    {
        if (SetField(ref isFavorite, favorite, nameof(IsFavorite)))
        {
            OnPropertyChanged(nameof(FavoriteGlyph));
        }
    }

    public void SetName(string value)
    {
        SetField(ref name, value, nameof(Name));
    }

    public void SetNotes(string? value)
    {
        if (SetField(ref notes, value, nameof(Notes)))
        {
            OnPropertyChanged(nameof(NotesDisplay));
        }
    }

    public void SetUpdatedAt(DateTimeOffset value)
    {
        if (SetField(ref updatedAt, value, nameof(UpdatedAt)))
        {
            OnPropertyChanged(nameof(UpdatedAtText));
        }
    }

    public void SetCanOpenStatistics(bool value)
    {
        if (SetField(ref canOpenStatistics, value, nameof(CanOpenStatistics)))
        {
            ((WorkspaceCommand)OpenStatisticsCommand).Refresh();
        }
    }

    public void RaiseCanExecuteChanged()
    {
        ((WorkspaceAsyncCommand)ToggleFavoriteCommand).Refresh();
        ((WorkspaceCommand)RenameCommand).Refresh();
        ((WorkspaceCommand)EditNotesCommand).Refresh();
        ((WorkspaceCommand)OpenStatisticsCommand).Refresh();
    }
}

public enum BoxelSearchLibrarySortColumn
{
    Name,
    Created,
    Modified,
    Progress,
}

public sealed record BoxelSurveyStatsFocusRequest(IReadOnlyList<string> Prefixes, char LowMassCode);
