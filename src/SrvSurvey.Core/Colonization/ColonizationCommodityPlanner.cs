using System.Text.Json.Serialization;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Colonization;

public sealed class ColonizationCommodityPlanRequest
{
    public required IEnumerable<ColonizationProject> Projects { get; init; }

    public IEnumerable<string>? HiddenBuildIds { get; init; }

    public string? PrimaryBuildId { get; init; }

    /// <summary>Carrier used to provision planned sites; zero includes all commander carriers.</summary>
    public long PlanningCarrierMarketId { get; init; }

    /// <summary>Checked carriers for cargo calculations; an empty list includes no carrier cargo.</summary>
    public IReadOnlyList<long>? PlanningCarrierMarketIds { get; init; }

    public string? CommanderName { get; init; }

    public IReadOnlyList<ColonizationFleetCarrier>? FleetCarriers { get; init; }

    public CargoSnapshot? ShipCargo { get; init; }

    public required ColonizationConstructionSnapshot Construction { get; init; }

    public MarketSnapshot? Market { get; init; }
}

public static class ColonizationCommodityPlanner
{
    private static readonly IReadOnlyDictionary<string, string> Categories = CreateCategories();

    private static readonly IReadOnlyDictionary<string, string> DisplayNames = CreateDisplayNames();

    /// <summary>Builds one commodity plan from selected projects, checked carrier inventory, ship cargo and the current depot.</summary>
    public static ColonizationCommodityPlan Create(ColonizationCommodityPlanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Projects);
        ArgumentNullException.ThrowIfNull(request.Construction);
        IEnumerable<ColonizationProject> projects = request.Projects;
        ColonizationConstructionSnapshot construction = request.Construction;
        ColonizationProject[] allProjects = projects.Where(project => !project.IsComplete).ToArray();
        HashSet<string> hidden = request.HiddenBuildIds?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        IReadOnlyList<ColonizationFleetCarrier> carriers = request.FleetCarriers ?? [];
        ColonizationDockingSnapshot? dock = construction.CurrentDock;
        ColonizationConstructionDepotSnapshot? depot = construction.CurrentDepot;
        bool atConstructionSite = dock is { IsConstructionSite: true };
        bool hasCurrentDepot = atConstructionSite && depot is not null && dock!.MarketId == depot.MarketId;
        ColonizationProject? localProject = atConstructionSite
            ? allProjects.FirstOrDefault(project =>
                project.SystemAddress == dock!.SystemAddress && project.MarketId == dock.MarketId
            )
            : null;
        ColonizationProject[] relevantProjects = SelectProjects(
            allProjects,
            hidden,
            request.PrimaryBuildId,
            atConstructionSite,
            localProject
        );
        ColonizationFleetCarrier[] relevantCarriers = SelectCarriers(
            relevantProjects,
            carriers,
            atConstructionSite && localProject is null,
            request.PlanningCarrierMarketId,
            request.PlanningCarrierMarketIds
        );
        Dictionary<string, Requirement> requirements = hasCurrentDepot
            ? CreateDepotRequirements(depot!)
            : CreateProjectRequirements(relevantProjects);
        IGrouping<string, CargoItem>[] cargoGroups =
            request.ShipCargo?.Inventory.GroupBy(item => Normalize(item.Name)).ToArray() ?? [];
        Dictionary<string, string?> cargoNames = cargoGroups.ToDictionary(
            group => group.Key,
            group => group.Select(item => item.LocalizedName).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)),
            StringComparer.OrdinalIgnoreCase
        );
        Dictionary<string, int> shipCounts = cargoGroups.ToDictionary(
            group => group.Key,
            group => group.Sum(item => Math.Max(0, item.Count)),
            StringComparer.OrdinalIgnoreCase
        );
        Dictionary<string, int> carrierCounts = SumCarrierCargo(relevantCarriers);
        LocalMarketContext localMarket = GetLocalMarketContext(request.Market, dock);
        bool dockedAtLinkedCarrier =
            dock is not null && relevantCarriers.Any(carrier => carrier.MarketId == dock.MarketId);
        bool isDockedAtUntrackedFleetCarrier =
            dock is not null
            && string.Equals(dock.StationType, "FleetCarrier", StringComparison.OrdinalIgnoreCase)
            && !carriers.Any(carrier => carrier.MarketId == dock.MarketId);
        var rowContext = new CommodityRowContext
        {
            Projects = relevantProjects,
            CommanderName = request.CommanderName,
            CargoNames = cargoNames,
            ShipCounts = shipCounts,
            CarrierCounts = carrierCounts,
            LocalMarket = localMarket,
            Capacity = Math.Max(0, construction.ShipCargoCapacity),
            DockedAtLinkedCarrier = dockedAtLinkedCarrier,
        };
        ColonizationCommodityPlanRow[] rows = requirements
            .Where(requirement => requirement.Value.Remaining > 0)
            .Select(requirement => CreateRow(requirement.Key, requirement.Value, rowContext))
            .OrderBy(row => row.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        long totalRemaining = rows.Sum(row => (long)row.Needed);
        long carrierCovered = rows.Sum(row => Math.Min((long)row.Needed, row.OnFleetCarriers));
        long carrierDeficit = Math.Max(0, totalRemaining - carrierCovered);
        int capacity = Math.Max(0, construction.ShipCargoCapacity);
        return new ColonizationCommodityPlan
        {
            Title = CreateTitle(relevantProjects, dock, localProject, atConstructionSite),
            ProjectNames = relevantProjects
                .Select(project => $"{project.BuildName} ({project.BuildType})")
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            Rows = rows,
            FleetCarriers = relevantCarriers,
            TotalRemaining = totalRemaining,
            TripsInCurrentShip = capacity > 0 ? (long?)Math.Ceiling(totalRemaining / (double)capacity) : null,
            FleetCarrierDeficit = carrierDeficit,
            FleetCarrierDeficitTrips = capacity > 0 ? (long?)Math.Ceiling(carrierDeficit / (double)capacity) : null,
            IsAtConstructionSite = atConstructionSite,
            IsLocalProjectUntracked = atConstructionSite && localProject is null,
            IsDockedAtUntrackedFleetCarrier = isDockedAtUntrackedFleetCarrier,
            IsConstructionComplete = hasCurrentDepot && depot?.IsComplete == true,
            IsConstructionFailed = hasCurrentDepot && depot?.IsFailed == true,
        };
    }

    private static ColonizationProject[] SelectProjects(
        ColonizationProject[] projects,
        HashSet<string> hidden,
        string? primaryBuildId,
        bool atConstructionSite,
        ColonizationProject? localProject
    )
    {
        if (atConstructionSite)
        {
            return localProject is null ? [] : [localProject];
        }

        ColonizationProject? primary = projects.FirstOrDefault(project =>
            string.Equals(project.BuildId, primaryBuildId, StringComparison.OrdinalIgnoreCase)
        );
        return primary is not null ? [primary] : projects.Where(project => !hidden.Contains(project.BuildId)).ToArray();
    }

    /// <summary>Uses explicit checked carriers when supplied, retaining project-linked selection for legacy callers.</summary>
    private static ColonizationFleetCarrier[] SelectCarriers(
        IReadOnlyList<ColonizationProject> projects,
        IReadOnlyList<ColonizationFleetCarrier> carriers,
        bool includeAll,
        long planningCarrierMarketId,
        IReadOnlyList<long>? planningCarrierMarketIds
    )
    {
        var checkedIds = planningCarrierMarketIds?.ToHashSet();
        if (includeAll)
        {
            return carriers.Where(carrier => checkedIds is null || checkedIds.Contains(carrier.MarketId)).ToArray();
        }

        var marketIds = projects
            .Where(project => !project.IsPlanned)
            .SelectMany(project => project.LinkedFleetCarriers)
            .Select(carrier => carrier.MarketId)
            .ToHashSet();
        bool hasPlans = projects.Any(project => project.IsPlanned);
        return carriers
            .Where(carrier =>
                (checkedIds is null || checkedIds.Contains(carrier.MarketId))
                && (
                    checkedIds is not null
                    || marketIds.Contains(carrier.MarketId)
                    || (hasPlans && (planningCarrierMarketId <= 0 || carrier.MarketId == planningCarrierMarketId))
                )
            )
            .DistinctBy(carrier => carrier.MarketId)
            .ToArray();
    }

    private static Dictionary<string, Requirement> CreateDepotRequirements(ColonizationConstructionDepotSnapshot depot)
    {
        return depot
            .Resources.GroupBy(resource => Normalize(resource.Name))
            .ToDictionary(
                group => group.Key,
                group => new Requirement(
                    group.Sum(resource => resource.RemainingAmount),
                    group
                        .Select(resource => resource.LocalizedName)
                        .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))
                ),
                StringComparer.OrdinalIgnoreCase
            );
    }

    private static Dictionary<string, Requirement> CreateProjectRequirements(
        IReadOnlyList<ColonizationProject> projects
    )
    {
        return projects
            .SelectMany(project => project.Commodities)
            .GroupBy(pair => Normalize(pair.Key))
            .ToDictionary(
                group => group.Key,
                group => new Requirement(group.Sum(pair => Math.Max(0, pair.Value)), null),
                StringComparer.OrdinalIgnoreCase
            );
    }

    private static ColonizationCommodityPlanRow CreateRow(
        string commodity,
        Requirement requirement,
        CommodityRowContext context
    )
    {
        string[] assigners = context
            .Projects.SelectMany(project => project.Commanders)
            .Where(pair =>
                pair.Value.Any(assigned =>
                    string.Equals(Normalize(assigned), commodity, StringComparison.OrdinalIgnoreCase)
                )
            )
            .Select(pair => pair.Key)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        bool assignedToCommander =
            !string.IsNullOrWhiteSpace(context.CommanderName)
            && assigners.Contains(context.CommanderName, StringComparer.OrdinalIgnoreCase);
        string? localizedName =
            requirement.LocalizedName
            ?? context.CargoNames.GetValueOrDefault(commodity)
            ?? context.LocalMarket.LocalizedNames.GetValueOrDefault(commodity);
        int inShip = Math.Max(0, context.ShipCounts.GetValueOrDefault(commodity));
        int onCarriers = Math.Max(0, context.CarrierCounts.GetValueOrDefault(commodity));
        bool isAvailable = context.LocalMarket.AvailableCommodities.Contains(commodity);
        int carrierDeficit = Math.Max(0, requirement.Remaining - onCarriers);
        return new ColonizationCommodityPlanRow
        {
            Commodity = commodity,
            DisplayName = string.IsNullOrWhiteSpace(localizedName)
                ? DisplayNames.GetValueOrDefault(commodity, commodity)
                : localizedName,
            Category = Categories.GetValueOrDefault(commodity, "Other"),
            Needed = requirement.Remaining,
            InShip = inShip,
            OnFleetCarriers = onCarriers,
            IsAssignedToCommander = assignedToCommander,
            IsAssignedToOther = !assignedToCommander && assigners.Length > 0,
            IsAvailableAtCurrentMarket = isAvailable,
            IsUnavailableAtCurrentMarket = context.LocalMarket.HasAvailableCommodities && !isAvailable,
            CanCompleteFleetCarrierLoad =
                isAvailable
                && !context.DockedAtLinkedCarrier
                && carrierDeficit > 0
                && context.Capacity > carrierDeficit,
        };
    }

    private sealed class CommodityRowContext
    {
        public required IReadOnlyList<ColonizationProject> Projects { get; init; }

        public string? CommanderName { get; init; }

        public required IReadOnlyDictionary<string, string?> CargoNames { get; init; }

        public required IReadOnlyDictionary<string, int> ShipCounts { get; init; }

        public required IReadOnlyDictionary<string, int> CarrierCounts { get; init; }

        public required LocalMarketContext LocalMarket { get; init; }

        public int Capacity { get; init; }

        public bool DockedAtLinkedCarrier { get; init; }
    }

    private static LocalMarketContext GetLocalMarketContext(MarketSnapshot? market, ColonizationDockingSnapshot? dock)
    {
        if (
            market is null
            || dock?.Timestamp is null
            || market.MarketId != dock.MarketId
            || market.Timestamp <= dock.Timestamp
        )
        {
            return LocalMarketContext.Empty;
        }

        MarketItem[] availableItems = market.Items.Where(item => item.Stock > 0).ToArray();
        return new LocalMarketContext(
            availableItems.Length > 0,
            availableItems.Select(item => item.Commodity).ToHashSet(StringComparer.OrdinalIgnoreCase),
            market
                .Items.Where(item => !string.IsNullOrWhiteSpace(item.LocalizedName))
                .GroupBy(item => item.Commodity, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.First().LocalizedName!,
                    StringComparer.OrdinalIgnoreCase
                )
        );
    }

    /// <summary>Counts each carrier once and treats commodity aliases as alternate stock reports.</summary>
    private static Dictionary<string, int> SumCarrierCargo(IReadOnlyList<ColonizationFleetCarrier> carriers)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (ColonizationFleetCarrier carrier in carriers.DistinctBy(carrier => carrier.MarketId))
        {
            foreach (KeyValuePair<string, int> pair in ColonizationCarrierInventory.NormalizeStock(carrier.Cargo))
            {
                string commodity = Normalize(pair.Key);
                result[commodity] = checked(result.GetValueOrDefault(commodity) + Math.Max(0, pair.Value));
            }
        }

        return result;
    }

    private static string CreateTitle(
        ColonizationProject[] projects,
        ColonizationDockingSnapshot? dock,
        ColonizationProject? localProject,
        bool atConstructionSite
    )
    {
        if (atConstructionSite)
        {
            return localProject is null
                ? dock?.DefaultProjectName ?? "Construction site"
                : $"{localProject.BuildName} ({localProject.BuildType})";
        }

        return projects.Length == 1
            ? $"{projects[0].BuildName} ({projects[0].BuildType})"
            : $"{projects.Length:N0} projects";
    }

    /// <summary>Uses the shared inventory identity for project, ship, and carrier quantities.</summary>
    private static string Normalize(string value)
    {
        return ColonizationCarrierInventory.CommodityKey(value);
    }

    private static Dictionary<string, string> CreateCategories()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        AddCategory(result, "Chemicals", "liquidoxygen", "pesticides", "surfacestabilisers", "water");
        AddCategory(result, "Consumer items", "evacuationshelter", "survivalequipment");
        AddCategory(
            result,
            "Foods",
            "animalmeat",
            "coffee",
            "fish",
            "foodcartridges",
            "fruitandvegetables",
            "grain",
            "tea"
        );
        AddCategory(
            result,
            "Industrial materials",
            "ceramiccomposites",
            "cmmcomposite",
            "insulatingmembrane",
            "polymers",
            "semiconductors",
            "superconductors"
        );
        AddCategory(result, "Legal drugs", "beer", "liquor", "wine");
        AddCategory(
            result,
            "Machinery",
            "buildingfabricators",
            "cropharvesters",
            "emergencypowercells",
            "geologicalequipment",
            "microbialfurnaces",
            "heliostaticfurnaces",
            "mineralextractors",
            "powergenerators",
            "thermalcoolingunits",
            "waterpurifiers"
        );
        AddCategory(
            result,
            "Medicines",
            "agriculturalmedicines",
            "basicmedicines",
            "combatstabilisers",
            "combatstabilizers"
        );
        AddCategory(result, "Metals", "aluminium", "copper", "steel", "titanium");
        AddCategory(
            result,
            "Technology",
            "advancedcatalysers",
            "autofabricators",
            "bioreducinglichen",
            "computercomponents",
            "hazardousenvironmentsuits",
            "landenrichmentsystems",
            "terrainenrichmentsystems",
            "medicaldiagnosticequipment",
            "microcontrollers",
            "muonimager",
            "mutomimager",
            "resonatingseparators",
            "robotics",
            "structuralregulators"
        );
        AddCategory(result, "Textiles", "militarygradefabrics");
        AddCategory(result, "Waste", "biowaste");
        AddCategory(result, "Weapons", "battleweapons", "nonlethalweapons", "reactivearmour");
        return result;
    }

    private static void AddCategory(
        Dictionary<string, string> destination,
        string category,
        params string[] commodities
    )
    {
        foreach (string commodity in commodities)
        {
            destination[commodity] = category;
        }
    }

    private static Dictionary<string, string> CreateDisplayNames()
    {
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["liquidoxygen"] = "Liquid oxygen",
            ["pesticides"] = "Pesticides",
            ["surfacestabilisers"] = "Surface stabilisers",
            ["water"] = "Water",
            ["evacuationshelter"] = "Evacuation shelter",
            ["survivalequipment"] = "Survival equipment",
            ["animalmeat"] = "Animal meat",
            ["coffee"] = "Coffee",
            ["fish"] = "Fish",
            ["foodcartridges"] = "Food cartridges",
            ["fruitandvegetables"] = "Fruit and vegetables",
            ["grain"] = "Grain",
            ["tea"] = "Tea",
            ["ceramiccomposites"] = "Ceramic composites",
            ["cmmcomposite"] = "CMM composite",
            ["insulatingmembrane"] = "Insulating membrane",
            ["polymers"] = "Polymers",
            ["semiconductors"] = "Semiconductors",
            ["superconductors"] = "Superconductors",
            ["beer"] = "Beer",
            ["liquor"] = "Liquor",
            ["wine"] = "Wine",
            ["buildingfabricators"] = "Building fabricators",
            ["cropharvesters"] = "Crop harvesters",
            ["emergencypowercells"] = "Emergency power cells",
            ["geologicalequipment"] = "Geological equipment",
            ["microbialfurnaces"] = "Microbial furnaces",
            ["heliostaticfurnaces"] = "Heliostatic furnaces",
            ["mineralextractors"] = "Mineral extractors",
            ["powergenerators"] = "Power generators",
            ["thermalcoolingunits"] = "Thermal cooling units",
            ["waterpurifiers"] = "Water purifiers",
            ["agriculturalmedicines"] = "Agri-medicines",
            ["basicmedicines"] = "Basic medicines",
            ["combatstabilisers"] = "Combat stabilisers",
            ["combatstabilizers"] = "Combat stabilisers",
            ["aluminium"] = "Aluminium",
            ["copper"] = "Copper",
            ["steel"] = "Steel",
            ["titanium"] = "Titanium",
            ["advancedcatalysers"] = "Advanced catalysers",
            ["autofabricators"] = "Auto-fabricators",
            ["bioreducinglichen"] = "Bioreducing lichen",
            ["computercomponents"] = "Computer components",
            ["hazardousenvironmentsuits"] = "H.E. suits",
            ["landenrichmentsystems"] = "Land enrichment systems",
            ["terrainenrichmentsystems"] = "Terrain enrichment systems",
            ["medicaldiagnosticequipment"] = "Medical diagnostic equipment",
            ["microcontrollers"] = "Micro controllers",
            ["muonimager"] = "Muon imager",
            ["mutomimager"] = "Mutom imager",
            ["resonatingseparators"] = "Resonating separators",
            ["robotics"] = "Robotics",
            ["structuralregulators"] = "Structural regulators",
            ["militarygradefabrics"] = "Military grade fabrics",
            ["biowaste"] = "Bio-waste",
            ["battleweapons"] = "Battle weapons",
            ["nonlethalweapons"] = "Non-lethal weapons",
            ["reactivearmour"] = "Reactive armour",
        };
    }

    private sealed record Requirement(int Remaining, string? LocalizedName);

    private sealed record LocalMarketContext(
        bool HasAvailableCommodities,
        IReadOnlySet<string> AvailableCommodities,
        IReadOnlyDictionary<string, string> LocalizedNames
    )
    {
        public static LocalMarketContext Empty { get; } =
            new(
                false,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            );
    }
}

public sealed record ColonizationCommodityPlan
{
    public required string Title { get; init; }

    public required IReadOnlyList<string> ProjectNames { get; init; }

    public required IReadOnlyList<ColonizationCommodityPlanRow> Rows { get; init; }

    public required IReadOnlyList<ColonizationFleetCarrier> FleetCarriers { get; init; }

    public long TotalRemaining { get; init; }

    public long? TripsInCurrentShip { get; init; }

    public long FleetCarrierDeficit { get; init; }

    public long? FleetCarrierDeficitTrips { get; init; }

    public bool IsAtConstructionSite { get; init; }

    public bool IsLocalProjectUntracked { get; init; }

    public bool IsDockedAtUntrackedFleetCarrier { get; init; }

    public bool IsConstructionComplete { get; init; }

    public bool IsConstructionFailed { get; init; }

    public bool HasContent =>
        Rows.Count > 0
        || IsAtConstructionSite
        || IsDockedAtUntrackedFleetCarrier
        || IsConstructionComplete
        || IsConstructionFailed;
}

public sealed record ColonizationCommodityPlanRow
{
    public required string Commodity { get; init; }

    public required string DisplayName { get; init; }

    public required string Category { get; init; }

    public int Needed { get; init; }

    public int InShip { get; init; }

    public int OnFleetCarriers { get; init; }

    public bool IsAssignedToCommander { get; init; }

    public bool IsAssignedToOther { get; init; }

    public bool IsAvailableAtCurrentMarket { get; init; }

    public bool IsUnavailableAtCurrentMarket { get; init; }

    public bool CanCompleteFleetCarrierLoad { get; init; }

    public bool ShipHasEnough => InShip >= Needed;

    public bool FleetCarriersHaveEnough => OnFleetCarriers >= Needed;

    public bool HasSurplusInShip => InShip > Needed;
}

public sealed record ColonizationFleetCarrier
{
    [JsonIgnore]
    public bool IsProjectOnly { get; init; }

    [JsonPropertyName("owner")]
    public string? Owner { get; init; }

    [JsonPropertyName("systemName")]
    public string? SystemName { get; init; }

    [JsonPropertyName("access")]
    public string? Access { get; init; }

    [JsonPropertyName("notorious")]
    public bool Notorious { get; init; }

    [JsonPropertyName("marketId")]
    public long MarketId { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("displayName")]
    public string DisplayName { get; init; } = string.Empty;

    [JsonPropertyName("lastRefresh")]
    public DateTimeOffset? LastRefresh { get; init; }

    [JsonPropertyName("cargo")]
    public Dictionary<string, int> Cargo { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record ColonizationFleetCarrierRegistration
{
    [JsonPropertyName("marketId")]
    public long MarketId { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("displayName")]
    public string DisplayName { get; init; } = string.Empty;

    // Raven's legacy contract treats null as "preserve server cargo". Keeping
    // this separate from ColonizationFleetCarrier prevents an empty local
    // collection from erasing an existing carrier inventory during linking.
    [JsonPropertyName("cargo")]
    public Dictionary<string, int>? Cargo { get; }
}
