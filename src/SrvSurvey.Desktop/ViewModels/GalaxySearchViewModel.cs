using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using SrvSurvey.Core.Search;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class GalaxySearchViewModel : WorkspaceObservable
{
    private readonly GalaxySearch search;
    private string currentName = string.Empty;
    private GalacticCoordinate? currentPosition;
    private string? customOrigin;
    private string massCode = "c";
    private bool expanded;
    private int pageIndex;
    private GalaxySearch.Scan? continuation;
    private IReadOnlyList<GalaxySearchHit> results = [];
    private string status = string.Empty;
    private IReadOnlyList<GalaxySearchHit> systems = [];
    private CancellationTokenSource? pending;

    internal GalaxySearchViewModel(GalaxySearch search)
    {
        this.search = search;
        SearchCommand = new WorkspaceAsyncCommand(SearchAsync);
        CancelCommand = new WorkspaceCommand(Cancel);
        UseCurrentCommand = new WorkspaceCommand(UseCurrent);
        PreviousPageCommand = new WorkspaceCommand(() => PageIndex--);
        NextPageCommand = new WorkspaceCommand(() => PageIndex++);
    }

    public ICommand SearchCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand UseCurrentCommand { get; }
    public ICommand PreviousPageCommand { get; }
    public ICommand NextPageCommand { get; }
    public bool IsSearching => pending is not null;
    public bool CanCancel => IsSearching || continuation is not null;
    public string SearchButtonText => continuation is null ? "Search" : "Continue searching";
    public bool HasLocation => currentName.Length > 0;

    public string Origin
    {
        get => customOrigin ?? currentName;
        set
        {
            if (value != Origin)
            {
                customOrigin = value ?? string.Empty;
                Reset();
            }
        }
    }

    public string MassCode
    {
        get => massCode;
        set
        {
            if (value is { Length: 1 } && BoxelAddress.IsValidMassCode(value[0]) && Set(ref massCode, value))
            {
                OnPropertyChanged(nameof(RangeHint));
                Reset();
            }
        }
    }

    public bool Expanded
    {
        get => expanded;
        set
        {
            if (Set(ref expanded, value))
            {
                OnPropertyChanged(nameof(RangeHint));
                Reset();
            }
        }
    }

    public string RangeHint =>
        LocalizationCatalog.TranslateTemplate(
            "Up to {0} systems within {1} ly, nearest first.",
            GalaxySearch.Limit.ToString(CultureInfo.CurrentCulture),
            GalaxySearch.Radius(MassCode[0], Expanded).ToString("N0", CultureInfo.CurrentCulture)
        );

    public ObservableCollection<int> PageNumbers { get; } = [];
    public bool CanGoBack => PageIndex > 0;
    public bool CanGoForward => PageIndex + 1 < PageNumbers.Count;
    public string PageSummary =>
        LocalizationCatalog.TranslateTemplate(
            "Page {0} of {1} · {2} systems",
            (PageIndex + 1).ToString(CultureInfo.CurrentCulture),
            PageNumbers.Count.ToString(CultureInfo.CurrentCulture),
            results.Count.ToString(CultureInfo.CurrentCulture)
        );

    public int PageIndex
    {
        get => pageIndex;
        set
        {
            if (value >= 0 && value < PageNumbers.Count && Set(ref pageIndex, value))
            {
                ShowPage();
            }
        }
    }

    public IReadOnlyList<GalaxySearchHit> Systems
    {
        get => systems;
        private set => Set(ref systems, value);
    }

    public string Status
    {
        get => status;
        private set => Set(ref status, value);
    }

    internal void UpdateLocation(string? name, GalacticCoordinate? position, bool profileChanged)
    {
        if (!profileChanged && currentName == (name ?? string.Empty) && position == currentPosition)
        {
            return;
        }
        currentName = name ?? string.Empty;
        currentPosition = position;
        OnPropertyChanged(nameof(HasLocation));
        if (profileChanged || customOrigin is null)
        {
            UseCurrent();
        }
    }

    private void UseCurrent()
    {
        customOrigin = null;
        Reset();
    }

    private void ShowPage()
    {
        Systems = results.Skip(PageIndex * GalaxySearch.PageSize).Take(GalaxySearch.PageSize).ToArray();
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(PageSummary));
    }

    private void UpdateResults(IReadOnlyList<GalaxySearchHit> snapshot)
    {
        if (snapshot.Count <= results.Count)
        {
            return;
        }

        results = snapshot;
        while (PageNumbers.Count * GalaxySearch.PageSize < results.Count)
        {
            PageNumbers.Add(PageNumbers.Count + 1);
        }
        if (Systems.Count < GalaxySearch.PageSize)
        {
            ShowPage();
            OnPropertyChanged(nameof(PageIndex));
        }
        else
        {
            OnPropertyChanged(nameof(CanGoForward));
            OnPropertyChanged(nameof(PageSummary));
        }
    }

    private void ClearResults()
    {
        results = [];
        Systems = [];
        pageIndex = 0;
        PageNumbers.Clear();
    }

    private void Reset()
    {
        Cancel();
        ClearResults();
        Status = string.Empty;
        OnPropertyChanged(nameof(Origin));
    }

    internal void Cancel()
    {
        if (CanCancel)
        {
            pending?.Cancel();
            continuation = null;
            Status = "Search cancelled.";
            NotifySearchState();
        }
    }

    private void NotifySearchState()
    {
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(SearchButtonText));
    }

    public async Task SearchAsync()
    {
        if (IsSearching || string.IsNullOrWhiteSpace(Origin))
        {
            return;
        }

        GalaxySearch.Scan? previous = continuation;
        if (previous is null)
        {
            ClearResults();
        }
        continuation = null;
        using var cancellation = new CancellationTokenSource();
        pending = cancellation;
        NotifySearchState();
        Status = "Searching nearby boxels…";
        try
        {
            var progress = new Progress<IReadOnlyList<GalaxySearchHit>>(snapshot =>
            {
                if (pending == cancellation && !cancellation.IsCancellationRequested)
                {
                    UpdateResults(snapshot);
                }
            });
            GalacticCoordinate? position = customOrigin is null ? currentPosition : null;
            GalaxySearchResult? result = previous is null
                ? await search.FindAsync(Origin.Trim(), position, MassCode[0], cancellation.Token, Expanded, progress)
                : await previous.ContinueAsync(cancellation.Token, progress);
            cancellation.Token.ThrowIfCancellationRequested();
            continuation = result?.Continuation;
            UpdateResults(result?.Systems ?? []);
            Status = result switch
            {
                null => "PEGE could not identify a unique system. Enter its full name or use your current location.",
                { Continuation: not null } =>
                    "Paused after 30 seconds. Continue searching to pick up where you left off.",
                { Incomplete: true } => "Some boxels were skipped because PEGE could not confirm their first system.",
                { Systems.Count: 0 } => "No populated boxels found in range. Try another mass code or origin.",
                _ => string.Empty,
            };
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Cancel and input changes already set the appropriate status.
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidDataException or JsonException)
        {
            if (!cancellation.IsCancellationRequested)
            {
                Status = GetErrorMessage(exception);
            }
        }
        finally
        {
            pending = null;
            NotifySearchState();
        }
    }

    private static string GetErrorMessage(Exception exception) =>
        exception is NotSupportedException
            ? "Galaxy Search requires an updated PEGE library. Install the latest SrvSurvey package."
            : "PEGE could not read the system positions. Try another origin or mass code.";
}
