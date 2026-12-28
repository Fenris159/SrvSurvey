using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Network;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class BiologyPredictionsViewModel : WorkspaceObservable, IDisposable
{
    private const string PredictionUnavailable = "Prediction unavailable";

    private readonly SystemSurveyViewModel survey;
    private readonly BiologyPredictionsSettingsStore settingsStore;
    private readonly WorkspaceAsyncCommand openWindowCommand;
    private readonly WorkspaceAsyncCommand openCanonnCommand;
    private readonly WorkspaceAsyncCommand openSpanshCommand;
    private readonly WorkspaceAsyncCommand openEdsmCommand;
    private readonly WorkspaceCommand expandAllCommand;
    private readonly WorkspaceCommand collapseAllCommand;
    private Func<Task<bool>>? windowOpener;
    private Func<Uri, Task<bool>>? uriLauncher;
    private IReadOnlyList<BiologyPredictionBodyViewModel> bodies = [];
    private bool currentBodyOnly;
    private int rowSize;
    private string systemName = "No biological signals";
    private long? systemAddress;
    private string scanProgress = "Waiting for a biological system scan.";
    private string confirmedReward = "0 CR";
    private string estimatedReward = PredictionUnavailable;
    private string firstFootfallEstimate = PredictionUnavailable;
    private string statusMessage = "Scan a system with biological signals to begin.";
    private string launchStatus = string.Empty;
    private bool disposed;

    public BiologyPredictionsViewModel(SystemSurveyViewModel survey, BiologyPredictionsSettingsStore settingsStore)
    {
        this.survey = survey ?? throw new ArgumentNullException(nameof(survey));
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        BiologyPredictionsPreferences preferences = settingsStore.Load();
        currentBodyOnly = preferences.CurrentBodyOnly;
        rowSize = preferences.RowSize;
        RowSizeOptions =
        [
            new BiologyPredictionRowSizeOption(1, "Compact"),
            new BiologyPredictionRowSizeOption(2, "Comfortable"),
            new BiologyPredictionRowSizeOption(3, "Large"),
        ];
        openWindowCommand = new WorkspaceAsyncCommand(OpenWindowAsync, () => windowOpener is not null && HasSystem);
        openCanonnCommand = new WorkspaceAsyncCommand(OpenCanonnAsync, CanOpenExternalLink);
        openSpanshCommand = new WorkspaceAsyncCommand(OpenSpanshAsync, CanOpenExternalLink);
        openEdsmCommand = new WorkspaceAsyncCommand(OpenEdsmAsync, CanOpenExternalLink);
        expandAllCommand = new WorkspaceCommand(ExpandAll, () => Bodies.Count > 0, guardExecute: false);
        collapseAllCommand = new WorkspaceCommand(CollapseAll, () => Bodies.Count > 0, guardExecute: false);
        survey.PropertyChanged += OnSurveyPropertyChanged;
        Refresh();
    }

    public IReadOnlyList<BiologyPredictionRowSizeOption> RowSizeOptions { get; }

    public IReadOnlyList<BiologyPredictionBodyViewModel> Bodies
    {
        get => bodies;
        private set
        {
            if (SetField(ref bodies, value))
            {
                OnPropertyChanged(nameof(HasBodies));
                OnPropertyChanged(nameof(HasSystem));
                RaiseCommands();
            }
        }
    }

    public bool HasBodies => Bodies.Count > 0;

    public bool HasSystem => SystemAddress is not null && HasBodies;

    public string SystemName
    {
        get => systemName;
        private set => SetField(ref systemName, value);
    }

    public long? SystemAddress
    {
        get => systemAddress;
        private set
        {
            if (SetField(ref systemAddress, value))
            {
                OnPropertyChanged(nameof(HasSystem));
                OnPropertyChanged(nameof(HasSystemAddress));
                OnPropertyChanged(nameof(SystemAddressText));
                RaiseCommands();
            }
        }
    }

    public bool HasSystemAddress => SystemAddress is > 0;

    public string SystemAddressText => SystemAddressFormatter.Format(SystemAddress);

    public string ScanProgress
    {
        get => scanProgress;
        private set => SetField(ref scanProgress, value);
    }

    public string ConfirmedReward
    {
        get => confirmedReward;
        private set => SetField(ref confirmedReward, value);
    }

    public string EstimatedReward
    {
        get => estimatedReward;
        private set => SetField(ref estimatedReward, value);
    }

    public string FirstFootfallEstimate
    {
        get => firstFootfallEstimate;
        private set => SetField(ref firstFootfallEstimate, value);
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public string LaunchStatus
    {
        get => launchStatus;
        private set
        {
            if (SetField(ref launchStatus, value))
            {
                OnPropertyChanged(nameof(HasLaunchStatus));
            }
        }
    }

    public bool HasLaunchStatus => !string.IsNullOrWhiteSpace(LaunchStatus);

    public bool CurrentBodyOnly
    {
        get => currentBodyOnly;
        set
        {
            if (!SetField(ref currentBodyOnly, value))
            {
                return;
            }

            SavePreferences();
            ApplyExpansionMode();
        }
    }

    public int RowSize
    {
        get => rowSize;
        private set
        {
            int normalized = Math.Clamp(value, 1, 3);
            if (!SetField(ref rowSize, normalized))
            {
                return;
            }

            OnPropertyChanged(nameof(SelectedRowSize));
            SavePreferences();
            Refresh();
        }
    }

    public BiologyPredictionRowSizeOption SelectedRowSize
    {
        get => RowSizeOptions.Single(option => option.Value == RowSize);
        set
        {
            if (value is not null)
            {
                RowSize = value.Value;
            }
        }
    }

    public ICommand OpenWindowCommand => openWindowCommand;

    public ICommand OpenCanonnCommand => openCanonnCommand;

    public ICommand OpenSpanshCommand => openSpanshCommand;

    public ICommand OpenEdsmCommand => openEdsmCommand;

    public ICommand ExpandAllCommand => expandAllCommand;

    public ICommand CollapseAllCommand => collapseAllCommand;

    public void SetWindowOpener(Func<Task<bool>>? opener)
    {
        windowOpener = opener;
        openWindowCommand.Refresh();
    }

    public void SetUriLauncher(Func<Uri, Task<bool>>? launcher)
    {
        uriLauncher = launcher;
        openCanonnCommand.Refresh();
        openSpanshCommand.Refresh();
        openEdsmCommand.Refresh();
    }

    public Task<bool> OpenCanonnAsync()
    {
        return LaunchUriAsync(
            new Uri(WellKnownUris.CanonnSignalsSystemPrefix + Uri.EscapeDataString(SystemName)),
            "Canonn Signals"
        );
    }

    public Task<bool> OpenSpanshAsync()
    {
        return LaunchUriAsync(
            new Uri(WellKnownUris.SpanshSystemPrefix + SystemAddress?.ToString(CultureInfo.InvariantCulture)),
            "Spansh"
        );
    }

    public Task<bool> OpenEdsmAsync()
    {
        return LaunchUriAsync(
            new Uri(WellKnownUris.EdsmSystemById64Prefix + SystemAddress?.ToString(CultureInfo.InvariantCulture)),
            "EDSM"
        );
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        survey.PropertyChanged -= OnSurveyPropertyChanged;
        windowOpener = null;
        uriLauncher = null;
    }

    private void OnSurveyPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (
            eventArgs.PropertyName
            is nameof(SystemSurveyViewModel.Snapshot)
                or nameof(SystemSurveyViewModel.BiologySurvey)
                or nameof(SystemSurveyViewModel.CurrentBiologyDiscoveryContext)
                or nameof(SystemSurveyViewModel.DisableBioPredictions)
        )
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        var expandedState = Bodies.ToDictionary(body => body.BodyId, body => body.IsExpanded);
        SystemScanSnapshot snapshot = survey.Snapshot;
        var overview = BiologySurveyViewModel.CreateSystemOverview(
            snapshot,
            survey.CurrentStatus,
            new BiologySurveySystemOverviewOptions(survey.DisableBioPredictions)
            {
                RewardThresholds = survey.BiologyRewardThresholds,
                PredictionEvaluator = survey.BiologyPredictionEvaluator,
                ReferenceCatalog = survey.BiologyReferenceCatalog,
                HighlightRegionalFirsts = survey.HighlightRegionalFirsts,
                DiscoveryContext = survey.CurrentBiologyDiscoveryContext,
                ConfirmedExternalBiologySignals = survey.ConfirmedExternalBiologySignals,
            }
        );
        if (overview is null)
        {
            SystemName = snapshot.SystemName ?? "No biological signals";
            SystemAddress = snapshot.SystemAddress;
            ScanProgress = "Waiting for a biological system scan.";
            ConfirmedReward = "0 CR";
            EstimatedReward = PredictionUnavailable;
            FirstFootfallEstimate = PredictionUnavailable;
            StatusMessage = "Scan a system with biological signals to begin.";
            Bodies = [];
            return;
        }

        double rowFontSize = RowSize switch
        {
            1 => 11d,
            3 => 15d,
            _ => 13d,
        };
        double rowVerticalPadding = RowSize switch
        {
            1 => 5d,
            3 => 10d,
            _ => 7d,
        };
        BiologyPredictionBodyViewModel[] bodyRows = overview
            .Bodies.Select(row =>
            {
                SystemScanBodySnapshot body = snapshot.Bodies.Single(candidate => candidate.BodyId == row.BodyId);
                BiologySurveyViewModel detail = BiologySurveyViewModel.CreateBodyDetail(
                    snapshot,
                    body.BodyId,
                    survey.CurrentExobiology,
                    new BiologySurveyBodyDetailOptions(
                        survey.HighlightRegionalFirsts,
                        survey.DimAnalyzedOrganisms,
                        survey.HideGeoCountInBioSystem,
                        survey.DisableBioPredictions
                    )
                    {
                        DiscoveryContext = survey.CurrentBiologyDiscoveryContext,
                        RewardThresholds = survey.BiologyRewardThresholds,
                        PredictionEvaluator = survey.BiologyPredictionEvaluator,
                        ReferenceCatalog = survey.BiologyReferenceCatalog,
                        ConfirmedExternalBiologySignals = survey.ConfirmedExternalBiologySignals,
                    }
                )!;
                bool isExpanded = expandedState.GetValueOrDefault(body.BodyId, !CurrentBodyOnly || row.IsCurrentBody);
                return new BiologyPredictionBodyViewModel(
                    new BiologyPredictionBodyOptions
                    {
                        BodyId = body.BodyId,
                        Name = body.Name,
                        DistanceText = FormatDistance(body.DistanceFromArrivalLs),
                        ProgressText = row.ProgressText,
                        RewardText = detail.RewardSummary,
                        IsFirstFootfall = body.IsFirstFootfall,
                        IsCurrent = row.IsCurrentBody,
                        IsDestination = row.IsDestination,
                        RequiresDss = detail.RequiresDss,
                        PredictionStatus = detail.PredictionStatus,
                        Organisms = detail
                            .Organisms.Select(organism =>
                                BiologyPredictionOrganismViewModel.Create(organism, rowFontSize, rowVerticalPadding)
                            )
                            .ToArray(),
                        IsExpanded = isExpanded,
                    }
                );
            })
            .ToArray();

        SystemName = overview.Heading;
        SystemAddress = snapshot.SystemAddress;
        ScanProgress = overview.ProgressText;
        ConfirmedReward = FormatCredits(CalculateConfirmedReward(snapshot));
        EstimatedReward = string.IsNullOrWhiteSpace(overview.RewardSummary)
            ? PredictionUnavailable
            : overview.RewardSummary;
        FirstFootfallEstimate = CalculateFirstFootfallEstimate(snapshot, overview.Bodies);
        string evaluatedBodies =
            bodyRows.Length == 1
                ? "Exact criteria evaluated for 1 biological body."
                : $"Exact criteria evaluated for {bodyRows.Length:N0} biological bodies.";
        string predictionStatus = bodyRows.Any(body => body.HasPredictionStatus)
            ? "Some bodies still need complete planet or parent-star scans."
            : evaluatedBodies;
        StatusMessage = survey.DisableBioPredictions
            ? "Exact predictions are disabled in system-survey settings."
            : predictionStatus;
        Bodies = bodyRows;
        if (CurrentBodyOnly)
        {
            ApplyExpansionMode();
        }
    }

    private void ApplyExpansionMode()
    {
        if (!CurrentBodyOnly)
        {
            foreach (BiologyPredictionBodyViewModel body in Bodies)
            {
                body.IsExpanded = true;
            }

            return;
        }

        int? preferredBodyId =
            (
                survey.CurrentStatus?.GuiFocus == GuiFocus.Fss
                    ? survey.Snapshot.LastDetailedBodyId
                    : survey.Snapshot.CurrentBodyId
            ) ?? (Bodies.FirstOrDefault(body => body.IsCurrent)?.BodyId);
        foreach (BiologyPredictionBodyViewModel body in Bodies)
        {
            body.IsExpanded = body.BodyId == preferredBodyId;
        }
    }

    private void ExpandAll()
    {
        if (CurrentBodyOnly)
        {
            CurrentBodyOnly = false;
        }

        foreach (BiologyPredictionBodyViewModel body in Bodies)
        {
            body.IsExpanded = true;
        }
    }

    private void CollapseAll()
    {
        foreach (BiologyPredictionBodyViewModel body in Bodies)
        {
            body.IsExpanded = false;
        }
    }

    private async Task<bool> OpenWindowAsync()
    {
        return windowOpener is not null && await windowOpener();
    }

    private bool CanOpenExternalLink()
    {
        return uriLauncher is not null && HasSystem;
    }

    private async Task<bool> LaunchUriAsync(Uri uri, string label)
    {
        if (uriLauncher is null || !HasSystem)
        {
            LaunchStatus = $"{LocalizationCatalog.TranslateLabel(label)} is unavailable until a system is loaded.";
            return false;
        }

        try
        {
            bool launched = await uriLauncher(uri);
            LaunchStatus = launched
                ? $"Opened {LocalizationCatalog.TranslateLabel(label)}."
                : $"The platform could not open {LocalizationCatalog.TranslateLabel(label)}.";
            return launched;
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            LaunchStatus = $"{LocalizationCatalog.TranslateLabel(label)} could not be opened: {exception.Message}";
            return false;
        }
    }

    private void SavePreferences()
    {
        settingsStore.Save(new BiologyPredictionsPreferences(CurrentBodyOnly, RowSize));
    }

    private void RaiseCommands()
    {
        openWindowCommand.Refresh();
        openCanonnCommand.Refresh();
        openSpanshCommand.Refresh();
        openEdsmCommand.Refresh();
        expandAllCommand.Refresh();
        collapseAllCommand.Refresh();
    }

    private static long CalculateConfirmedReward(SystemScanSnapshot snapshot)
    {
        return snapshot.Bodies.Sum(
            (SystemScanBodySnapshot body) =>
            {
                long reward = 0;
                int bonus = body.IsFirstFootfall ? 5 : 1;
                foreach (SystemOrganismSnapshot organism in body.Organisms)
                {
                    if (!organism.IsAnalyzed)
                    {
                        continue;
                    }

                    reward += (organism.Reward ?? 0) * bonus;
                }
                return reward;
            }
        );
    }

    private static string CalculateFirstFootfallEstimate(
        SystemScanSnapshot snapshot,
        IReadOnlyList<BiologyBodyRowViewModel> rows
    )
    {
        long minimum = 0L;
        long maximum = 0L;
        bool hasUnknown = false;
        foreach (BiologyBodyRowViewModel row in rows)
        {
            SystemScanBodySnapshot body = snapshot.Bodies.Single(candidate => candidate.BodyId == row.BodyId);
            int minimumMultiplier = body.IsFirstFootfall ? 5 : 1;
            int maximumMultiplier = body.WasFootfalled == true ? 1 : 5;
            if (body.IsFirstFootfall)
            {
                maximumMultiplier = 5;
            }
            minimum += row.MinimumReward * minimumMultiplier;
            maximum += row.MaximumReward * maximumMultiplier;
            hasUnknown |= row.HasUnknownReward;
        }

        return FormatRewardRange(minimum, maximum, hasUnknown);
    }

    private static string FormatRewardRange(long minimum, long maximum, bool hasUnknown)
    {
        string range =
            minimum == maximum ? FormatCredits(minimum) : $"{FormatCredits(minimum)} - {FormatCredits(maximum)}";
        return hasUnknown ? range + " + pending" : range;
    }

    private static string FormatCredits(long value)
    {
        return value switch
        {
            >= 1_000_000 => $"{value / 1_000_000d:N2} M CR",
            >= 1_000 => $"{value / 1_000d:N1} K CR",
            _ => $"{value:N0} CR",
        };
    }

    private static string FormatDistance(double distanceFromArrivalLs)
    {
        return distanceFromArrivalLs switch
        {
            >= 100_000 => $"{distanceFromArrivalLs / 1_000d:N1} K LS",
            > 0 => $"{distanceFromArrivalLs:N0} LS",
            _ => "Arrival distance unknown",
        };
    }
}

public sealed record BiologyPredictionRowSizeOption(int Value, string Label);

public sealed class BiologyPredictionBodyOptions
{
    public required int BodyId { get; init; }

    public required string Name { get; init; }

    public required string DistanceText { get; init; }

    public required string ProgressText { get; init; }

    public required string RewardText { get; init; }

    public required bool IsFirstFootfall { get; init; }

    public required bool IsCurrent { get; init; }

    public required bool IsDestination { get; init; }

    public required bool RequiresDss { get; init; }

    public required string PredictionStatus { get; init; }

    public required IReadOnlyList<BiologyPredictionOrganismViewModel> Organisms { get; init; }

    public required bool IsExpanded { get; init; }
}

public sealed class BiologyPredictionBodyViewModel : INotifyPropertyChanged
{
    private bool isExpanded;

    public BiologyPredictionBodyViewModel(BiologyPredictionBodyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        BodyId = options.BodyId;
        Name = options.Name;
        DistanceText = options.DistanceText;
        ProgressText = options.ProgressText;
        RewardText = options.RewardText;
        IsFirstFootfall = options.IsFirstFootfall;
        IsCurrent = options.IsCurrent;
        IsDestination = options.IsDestination;
        RequiresDss = options.RequiresDss;
        PredictionStatus = options.PredictionStatus;
        Organisms = options.Organisms;
        isExpanded = options.IsExpanded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int BodyId { get; }

    public string Name { get; }

    public string DistanceText { get; }

    public string ProgressText { get; }

    public string RewardText { get; }

    public bool HasReward => !string.IsNullOrWhiteSpace(RewardText);

    public bool IsFirstFootfall { get; }

    public bool IsCurrent { get; }

    public bool IsDestination { get; }

    public bool RequiresDss { get; }

    public string PredictionStatus { get; }

    public bool HasPredictionStatus => !string.IsNullOrWhiteSpace(PredictionStatus);

    public IReadOnlyList<BiologyPredictionOrganismViewModel> Organisms { get; }

    public bool IsExpanded
    {
        get => isExpanded;
        set
        {
            if (isExpanded == value)
            {
                return;
            }

            isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }
}

public sealed class BiologyPredictionOrganismViewModel
{
    public string DisplayName { get; init; } = string.Empty;

    public string GenusName { get; init; } = string.Empty;

    public string SampleDistanceText { get; init; } = string.Empty;

    public string RewardText { get; init; } = string.Empty;

    public bool IsAnalyzed { get; init; }

    public bool IsCommanderFirst { get; init; }

    public bool IsRegionalFirst { get; init; }

    public bool IsGlobalRegionalFirst { get; init; }

    public bool IsHighlightedFirst { get; init; }

    public bool IsCurrentSample { get; init; }

    public bool IsPrediction { get; init; }

    public bool IsGenusIdentified { get; init; }

    public bool IsUnknown { get; init; }

    public double RowOpacity { get; init; }

    public double RowFontSize { get; init; }

    public double RowVerticalPadding { get; init; }

    public long Reward { get; init; }

    public double RewardBucketOneMillions { get; init; }

    public double RewardBucketTwoMillions { get; init; }

    public double RewardBucketThreeMillions { get; init; }

    public bool HasSampleDistance => !string.IsNullOrWhiteSpace(SampleDistanceText);

    public static BiologyPredictionOrganismViewModel Create(
        BiologyOrganismRowViewModel source,
        double rowFontSize,
        double rowVerticalPadding
    )
    {
        ArgumentNullException.ThrowIfNull(source);
        return new BiologyPredictionOrganismViewModel
        {
            DisplayName = source.DisplayName,
            GenusName = source.GenusName,
            SampleDistanceText = source.SampleDistanceText,
            RewardText = source.RewardText,
            IsAnalyzed = source.IsAnalyzed,
            IsCommanderFirst = source.IsCommanderFirst,
            IsRegionalFirst = source.IsRegionalFirst,
            IsGlobalRegionalFirst = source.IsGlobalRegionalFirst,
            IsHighlightedFirst = source.IsHighlightedFirst,
            IsCurrentSample = source.IsCurrentSample,
            IsPrediction = source.IsPrediction,
            IsGenusIdentified = source.IsGenusIdentified,
            IsUnknown = source.IsUnknown,
            RowOpacity = source.RowOpacity,
            RowFontSize = rowFontSize,
            RowVerticalPadding = rowVerticalPadding,
            Reward = source.Reward,
            RewardBucketOneMillions = source.RewardBucketOneMillions,
            RewardBucketTwoMillions = source.RewardBucketTwoMillions,
            RewardBucketThreeMillions = source.RewardBucketThreeMillions,
        };
    }
}
