using System.Globalization;
using SrvSurvey.Core.Colonization;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class ProjectLinksEditor : WorkspaceObservable
{
    private string status = string.Empty;
    private bool busy;
    private ColonizationCarrierChoice[] choices;

    internal ProjectLinksEditor(ColonizationViewModel owner, ColonizationProject project, bool carriers)
    {
        Owner = owner;
        Project = project;
        Carriers = carriers;
        Version = owner.LinkVersion;
        choices = owner.LinkOptions();
        Rows = project
            .LinkedFleetCarriers.Where(link => link.MarketId > 0)
            .Select(link => new CarrierLinkRow(choices.First(item => item.MarketId == link.MarketId), choices, Refresh))
            .ToList();
        Commanders = project.Commanders.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList();
        Refresh();
        if (!CanEdit)
        {
            Status = "Only the project architect and linked commanders can change links here.";
        }
        else if (!owner.HasStoredRavenApiKey)
        {
            Status = "Save a Raven API key in Colonization settings to publish link changes.";
        }
    }

    public ColonizationViewModel Owner { get; }
    public ColonizationProject Project { get; }
    internal (int Profile, int Lifetime, long Dock) Version { get; }
    public bool Carriers { get; }
    public bool CanEdit => Owner.CanEditLinks(Project);
    public bool CanSave => CanEdit && Owner.HasStoredRavenApiKey;
    public string Title => Carriers ? "Edit carriers" : "Linked commanders";
    public List<CarrierLinkRow> Rows { get; private set; }
    internal List<string> Commanders { get; private set; }
    public IEnumerable<ProjectCommanderLink> CommanderRows =>
        Commanders.Select(name => new ProjectCommanderLink(
            name,
            ColonizationSiteVisibility.CommanderIsArchitect(Project.ArchitectName, name),
            Owner.CanRemoveCommander(Project, name)
        ));
    public bool HasDuplicates => Carriers && Rows.Any(row => row.HasDuplicates);
    public bool Empty => Carriers ? Rows.Count == 0 : Commanders.Count == 0;
    public bool Busy
    {
        get => busy;
        internal set => Set(ref busy, value);
    }
    public string Status
    {
        get => status;
        internal set => Set(ref status, value);
    }
    public IReadOnlyList<ColonizationCarrierChoice> Available { get; private set; } = [];
    internal IEnumerable<long> CarrierIds => Rows.Select(row => row.Selected.MarketId);

    public string Changes
    {
        get
        {
            IEnumerable<string> previous = Carriers
                ? Project
                    .LinkedFleetCarriers.Where(link => link.MarketId > 0)
                    .Select(link => link.MarketId.ToString(CultureInfo.InvariantCulture))
                : Project.Commanders.Keys;
            IEnumerable<string> next = Carriers
                ? CarrierIds.Select(id => id.ToString(CultureInfo.InvariantCulture))
                : Commanders;
            return string.Join(
                "   ",
                next.Except(previous, StringComparer.OrdinalIgnoreCase)
                    .Select(name => $"+ {name}")
                    .Concat(previous.Except(next, StringComparer.OrdinalIgnoreCase).Select(name => $"− {name}"))
            );
        }
    }

    internal void Refresh()
    {
        Available = choices.Where(item => !CarrierIds.Contains(item.MarketId)).ToArray();
        Changed(string.Empty);
    }

    internal void Add(ColonizationCarrierChoice? carrier, string name)
    {
        if (!CanEdit)
        {
            return;
        }
        if (Carriers && carrier is not null && Available.Contains(carrier))
        {
            Rows = [.. Rows, new CarrierLinkRow(carrier, choices, Refresh)];
        }
        else if (!Carriers && name.Length > 0 && !Commanders.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            Commanders = [.. Commanders, name];
        }
        Refresh();
    }

    internal void Remove(object? entry)
    {
        if (!CanEdit)
        {
            return;
        }
        if (entry is CarrierLinkRow row)
        {
            Rows = [.. Rows.Where(item => item != row)];
        }
        else if (entry is ProjectCommanderLink commander && Owner.CanRemoveCommander(Project, commander.Name))
        {
            Commanders = [.. Commanders.Where(item => item != commander.Name)];
        }
        Refresh();
    }

    internal async Task SearchAsync(string name)
    {
        if (Busy)
        {
            return;
        }
        if (name.Length == 0)
        {
            Refresh();
            Status = string.Empty;
            return;
        }
        Busy = true;
        try
        {
            ColonizationCarrierChoice[] matches = await Owner.SearchLinkCarriersAsync(this, name);
            choices = matches.Concat(choices).DistinctBy(item => item.MarketId).ToArray();
            Rows = Rows.Select(row => new CarrierLinkRow(
                    choices.First(item => item.MarketId == row.Selected.MarketId),
                    choices,
                    Refresh
                ))
                .ToList();
            Refresh();
            Available = Available.Where(item => matches.Any(match => match.MarketId == item.MarketId)).ToArray();
            Changed(nameof(Available));
            Status = (matches.Length, Available.Count) switch
            {
                (0, _) => "No carriers found.",
                (_, 0) => "All matching carriers are already linked.",
                _ => string.Empty,
            };
        }
        catch (Exception error) when (error is HttpRequestException or InvalidDataException or TaskCanceledException)
        {
            Status = error.Message;
        }
        finally
        {
            Busy = false;
        }
    }
}

public sealed record ProjectCommanderLink(string Name, bool IsArchitect, bool CanRemove);

public sealed class CarrierLinkRow : WorkspaceObservable
{
    private readonly Action refresh;
    private ColonizationCarrierChoice selected;

    internal CarrierLinkRow(ColonizationCarrierChoice current, ColonizationCarrierChoice[] options, Action refresh)
    {
        selected = current;
        this.refresh = refresh;
        Options = options
            .Where(item => item.Callsign == current.Callsign && ColonizationViewModel.IsCallsign(current.Callsign))
            .ToArray();
    }

    public ColonizationCarrierChoice[] Options { get; }
    public bool HasDuplicates => Options.Length > 1;
    public ColonizationCarrierChoice Selected
    {
        get => selected;
        set
        {
            if (value is not null && Set(ref selected, value))
            {
                refresh();
            }
        }
    }
}
