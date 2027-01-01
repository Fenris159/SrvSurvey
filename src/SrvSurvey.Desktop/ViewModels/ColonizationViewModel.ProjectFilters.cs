using System.Windows.Input;

namespace SrvSurvey.Desktop.ViewModels;

public sealed partial class ColonizationViewModel
{
    private static readonly ColonizationProjectSystemOption AllProjectSystems = new(null, "All Systems");
    private static readonly ColonizationProjectBuildOption AllProjectBuilds = new(
        ColonizationProjectBuildFilter.All,
        "All Projects"
    );
    private static readonly ColonizationCarrierChoice AllProjectCarriers = new(0, "All Carriers");
    private ColonizationCarrierChoice projectCarrierFilter = AllProjectCarriers;
    public IReadOnlyList<ColonizationCarrierChoice> ProjectCarrierOptions { get; private set; } = [AllProjectCarriers];
    public ColonizationCarrierChoice? ProjectCarrierFilter
    {
        get => projectCarrierFilter;
        set
        {
            if (value is not null && ProjectCarrierOptions.Contains(value) && SetField(ref projectCarrierFilter, value))
            {
                ApplyProjectFilters();
            }
        }
    }
    private ColonizationProjectSystemOption projectSystemFilter = AllProjectSystems;
    private ColonizationProjectBuildOption projectBuildFilter = AllProjectBuilds;
    private readonly WorkspaceTableSorter projectSorter = new(
        nameof(ColonizationProjectRowViewModel.ProgressSortValue),
        descending: true
    );
    private ICommand? sortProjectsCommand;

    public WorkspaceSortIndicators ProjectSortIndicators => new(projectSorter.Indicator);

    public ICommand SortProjectsCommand =>
        sortProjectsCommand ??= new WorkspaceParameterCommand(column =>
        {
            projectSorter.Toggle(column);
            ApplyProjectFilters();
            OnPropertyChanged(nameof(ProjectSortIndicators));
        });

    public IReadOnlyList<ColonizationProjectSystemOption> ProjectSystemOptions { get; private set; } =
    [AllProjectSystems];

    public IReadOnlyList<ColonizationProjectBuildOption> ProjectBuildOptions { get; } =
    [
        AllProjectBuilds,
        new(ColonizationProjectBuildFilter.Building, "Building"),
        new(ColonizationProjectBuildFilter.Loading, "Loading"),
        new(ColonizationProjectBuildFilter.Planning, "Planning"),
    ];

    public IReadOnlyList<ColonizationProjectRowViewModel> VisibleProjects { get; private set; } = [];

    public bool HasNoMatchingProjects => HasProjects && VisibleProjects.Count == 0;

    public ColonizationProjectSystemOption? ProjectSystemFilter
    {
        get => projectSystemFilter;
        set
        {
            if (value is not null && ProjectSystemOptions.Contains(value) && SetField(ref projectSystemFilter, value))
            {
                ApplyProjectFilters();
            }
        }
    }

    public ColonizationProjectBuildOption? ProjectBuildFilter
    {
        get => projectBuildFilter;
        set
        {
            if (value is not null && ProjectBuildOptions.Contains(value) && SetField(ref projectBuildFilter, value))
            {
                ApplyProjectFilters();
            }
        }
    }

    /// <summary>Clears Show for projects matching the selected system and build category.</summary>
    public void UncheckProjectSelection()
    {
        foreach (ColonizationProjectRowViewModel row in VisibleProjects)
        {
            row.IsShown = false;
        }
    }

    private void UpdateProjectFilters()
    {
        var linkedIds = AffiliatedLinks().Select(link => link.MarketId).ToHashSet();
        ProjectCarrierOptions =
        [
            AllProjectCarriers,
            .. ColonizationCarrierChoice
                .CreateOptions(AffiliatedCarriers())
                .Where(choice => linkedIds.Contains(choice.MarketId) && choice.MarketId > 0),
        ];
        projectCarrierFilter =
            ProjectCarrierOptions.FirstOrDefault(choice => choice.MarketId == projectCarrierFilter.MarketId)
            ?? AllProjectCarriers;
        OnPropertyChanged(nameof(ProjectCarrierOptions));
        OnPropertyChanged(nameof(ProjectCarrierFilter));
        ProjectSystemOptions =
        [
            AllProjectSystems,
            .. Projects
                .Select(row => row.SystemName.Trim())
                .Concat(
                    ShowUnaffiliatedProjectsInCurrentSystem && recovery.CurrentSystemName is { } current
                        ? [current]
                        : []
                )
                .Concat(projectSystemFilter.SystemName is { } selected ? [selected] : [])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(name => new ColonizationProjectSystemOption(name, name.Length == 0 ? "Unknown system" : name)),
        ];
        projectSystemFilter =
            ProjectSystemOptions.FirstOrDefault(option =>
                string.Equals(option.SystemName, projectSystemFilter.SystemName, StringComparison.OrdinalIgnoreCase)
            ) ?? AllProjectSystems;
        OnPropertyChanged(nameof(ProjectSystemOptions));
        OnPropertyChanged(nameof(ProjectSystemFilter));
        ApplyProjectFilters();
    }

    private void ResetProjectFilters()
    {
        projectCarrierFilter = AllProjectCarriers;
        OnPropertyChanged(nameof(ProjectCarrierFilter));
        projectSystemFilter = AllProjectSystems;
        projectBuildFilter = AllProjectBuilds;
        OnPropertyChanged(nameof(ProjectBuildFilter));
    }

    /// <summary>Reapplies system and build filters and refreshes summaries, shopping tags and carrier-action availability.</summary>
    private void ApplyProjectFilters()
    {
        VisibleProjects = projectSorter.Apply(
            Projects
                .Where(row =>
                    (
                        projectCarrierFilter.MarketId == 0
                        || row.Project.LinkedFleetCarriers?.Any(link => link.MarketId == projectCarrierFilter.MarketId)
                            == true
                    )
                    && (
                        projectSystemFilter.SystemName is null
                        || string.Equals(
                            row.SystemName.Trim(),
                            projectSystemFilter.SystemName,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    && (
                        projectBuildFilter.Value switch
                        {
                            ColonizationProjectBuildFilter.Planning => row.Project.IsPlanned,
                            ColonizationProjectBuildFilter.Building => !row.Project.IsPlanned
                                && !row.Project.IsComplete
                                && !row.Project.IsFleetCarrierLoading,
                            ColonizationProjectBuildFilter.Loading => !row.Project.IsPlanned
                                && !row.Project.IsComplete
                                && row.Project.IsFleetCarrierLoading,
                            _ => true,
                        }
                    )
                )
                .OrderBy(row => row.BuildName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Project.BuildId, StringComparer.Ordinal)
        );
        OnPropertyChanged(nameof(VisibleProjects));
        OnPropertyChanged(nameof(HasNoMatchingProjects));
        RaiseProjectCarrierCommandStates();
        RaiseHiddenShoppingSelections();
    }
}

public sealed record ColonizationProjectSystemOption(string? SystemName, string Label);

public enum ColonizationProjectBuildFilter
{
    All,
    Building,
    Planning,
    Loading,
}

public sealed record ColonizationProjectBuildOption(ColonizationProjectBuildFilter Value, string Label);
