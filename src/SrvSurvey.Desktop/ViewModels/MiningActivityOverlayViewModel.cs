using System.ComponentModel;
using SrvSurvey.Core.Mining;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class MiningActivityOverlayViewModel : WorkspaceObservable, IDisposable
{
    private readonly MiningWorkspaceViewModel? workspace;
    private readonly FiregroupsWorkspaceViewModel? firegroupsWorkspace;
    private IReadOnlyList<MiningProspectOverlayRowViewModel>? recentProspects;

    public MiningActivityOverlayViewModel(
        MiningWorkspaceViewModel? workspace,
        bool firegroups,
        FiregroupsWorkspaceViewModel? firegroupsWorkspace = null
    )
    {
        this.workspace = workspace;
        this.firegroupsWorkspace = firegroupsWorkspace;
        firegroupsWorkspace?.PropertyChanged += OnFiregroupsChanged;

        IsFiregroups = firegroups;
        workspace?.PropertyChanged += OnChanged;

        RefreshNotices();
    }

    public string Title => IsFiregroups ? "FIREGROUPS" : "MINING NOTIFICATIONS";
    public bool IsFiregroups { get; }
    public bool IsNotifications => !IsFiregroups;
    public double PanelWidth => IsFiregroups ? 220 : 360;
    public string GroupLabel => $"Group {(char)('A' + (firegroupsWorkspace?.ActiveGroupNumber ?? 0))}";
    public string PrimaryLabel =>
        "Primary: "
        + (
            firegroupsWorkspace is null
                ? LocalizationCatalog.TranslateLabel("Mining laser")
                : FormatModules(firegroupsWorkspace.ActiveGroup?.Primary)
        );
    public string SecondaryLabel =>
        "Secondary: "
        + (
            firegroupsWorkspace is null
                ? LocalizationCatalog.TranslateLabel("Collector limpet")
                : FormatModules(firegroupsWorkspace.ActiveGroup?.Secondary)
        );

    private static string FormatModules(IReadOnlyList<SrvSurvey.Core.Firegroups.FiregroupModule>? modules)
    {
        if (modules is not { Count: > 0 })
        {
            return LocalizationCatalog.TranslateLabel("Not assigned");
        }

        return string.Join(
            "\n",
            modules
                .Select(OverlayName)
                .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Select(group =>
                    LocalizationCatalog.TranslateLabel(group.Key)
                    + (group.Count() > 1 ? $" ×{group.Count()}" : string.Empty)
                )
        );
    }

    private static string OverlayName(SrvSurvey.Core.Firegroups.FiregroupModule module)
    {
        string name = module.Name.Trim();
        if (module.Symbol.Length == 0 || !name.EndsWith(')'))
        {
            return name;
        }

        int technicalDetails = name.LastIndexOf(" (", StringComparison.Ordinal);
        return technicalDetails > 0 ? name[..technicalDetails] : name;
    }

    private void OnFiregroupsChanged(object? sender, PropertyChangedEventArgs e)
    {
        Changed(nameof(GroupLabel));
        Changed(nameof(PrimaryLabel));
        Changed(nameof(SecondaryLabel));
    }

    public IReadOnlyList<MiningNotice> Refined { get; private set; } = [];
    public IReadOnlyList<MiningNotice> Collected { get; private set; } = [];
    public IReadOnlyList<MiningProspectOverlayRowViewModel> Prospects => recentProspects ??= ReadProspects();

    private MiningProspectOverlayRowViewModel[] ReadProspects() =>
        (workspace?.PersistentProspects ?? PreviewProspects).ToArray();

    public string ProspectReport =>
        Prospects.Count > 0
            ? string.Join(
                " · ",
                new[] { Prospects[0].Summary, Prospects[0].MaterialContentLabel }.Where(text => text.Length > 0)
            )
            : "";
    public bool HasProspectReport => Prospects.Count > 0;
    public bool HasQualifyingProspect => Prospects.Any(prospect => prospect.Qualifies);

    private static bool SameProspect(MiningProspectOverlayRowViewModel left, MiningProspectOverlayRowViewModel right) =>
        left == right with { Materials = left.Materials } && left.Materials.SequenceEqual(right.Materials);

    private void RefreshNotices()
    {
        Refined = OverlayListRetention.Keep(Refined, Notices.Where(n => n.Kind == "Refined").ToArray());
        Collected = OverlayListRetention.Keep(Collected, Notices.Where(n => n.Kind == "Collected").ToArray());
    }

    public bool HasRefined => Refined.Count > 0;
    public bool HasCollected => Collected.Count > 0;
    public string Cargo => workspace?.CargoSummary ?? "Cargo: 72 / 128 t · Limpets: 34";
    private IReadOnlyList<MiningNotice> Notices => workspace?.VisibleNotices ?? PreviewNotices;
    private static readonly MiningNotice[] PreviewNotices =
    [
        new(default, "Refined", "Platinum ×1"),
        new(default, "Collected", "Iron ×3"),
    ];
    private static readonly MiningProspectOverlayRowViewModel[] PreviewProspects =
    [
        CreatePreviewProspect("21:14:08", "Platinum 34.8% · Osmium 12.4%", "High", true),
        CreatePreviewProspect("21:13:42", "Platinum 22.1% · Bertrandite 8.5%", "Medium", false),
    ];

    private static MiningProspectOverlayRowViewModel CreatePreviewProspect(
        string time,
        string summary,
        string content,
        bool qualifies
    ) =>
        new(time, summary, content, qualifies)
        {
            Materials =
            [
                .. summary
                    .Split('·', StringSplitOptions.TrimEntries)
                    .Select((text, index) => new MiningProspectMaterialViewModel(text, qualifies && index == 0)),
            ],
        };

    public void Dispose()
    {
        workspace?.PropertyChanged -= OnChanged;
        firegroupsWorkspace?.PropertyChanged -= OnFiregroupsChanged;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (
            e.PropertyName
            is not (
                nameof(MiningWorkspaceViewModel.VisibleNotices)
                or nameof(MiningWorkspaceViewModel.CargoSummary)
                or nameof(MiningWorkspaceViewModel.CurrentProspectText)
                or nameof(MiningWorkspaceViewModel.HasCurrentProspect)
                or nameof(MiningWorkspaceViewModel.PersistentProspects)
                or nameof(MiningWorkspaceViewModel.HasPersistentProspects)
            )
        )
        {
            return;
        }

        RefreshNotices();
        recentProspects = OverlayListRetention.Keep(Prospects, ReadProspects(), SameProspect);
        foreach (
            string? name in new[]
            {
                nameof(GroupLabel),
                nameof(PrimaryLabel),
                nameof(SecondaryLabel),
                nameof(Refined),
                nameof(Collected),
                nameof(ProspectReport),
                nameof(HasProspectReport),
                nameof(Prospects),
                nameof(HasQualifyingProspect),
                nameof(HasRefined),
                nameof(HasCollected),
                nameof(Cargo),
            }
        )
        {
            Changed(name);
        }
    }
}
