using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using SrvSurvey.Core.Exobiology;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Search;

namespace SrvSurvey.Core.Exploration;

public sealed class SystemScanState
{
    private const string BiologicalSignal = "$SAA_SignalType_Biological;";
    private const string GeologicalSignal = "$SAA_SignalType_Geological;";
    private const string GeologicalCodexCategory = "$Codex_SubCategory_Geology_and_Anomalies;";
    private const string OrganicCodexCategory = "$Codex_SubCategory_Organic_Structures;";
    private const string FixedLifeCloud = "$Fixed_Event_Life_Cloud;";
    private const string FixedLifeRing = "$Fixed_Event_Life_Ring;";
    private const string BodyIdProperty = "BodyID";
    private const string BodyNameProperty = "BodyName";
    private static readonly IReadOnlyDictionary<string, double> EmptyComposition = new Dictionary<string, double>(
        StringComparer.OrdinalIgnoreCase
    ).AsReadOnly();
    private static readonly Lazy<ExobiologyReferenceCatalog> DefaultBioCatalog = new(
        ExobiologyReferenceCatalog.LoadEmbedded
    );

    private readonly Dictionary<int, BodyState> bodies = [];
    private readonly Dictionary<string, SignalState> signals = new(StringComparer.Ordinal);
    private long scanSequence;
    private bool isOdyssey = true;
    private readonly ExobiologyReferenceCatalog bioCatalog;

    public SystemScanState(ExobiologyReferenceCatalog? bioCatalog = null)
    {
        this.bioCatalog = bioCatalog ?? DefaultBioCatalog.Value;
    }

    public string? SystemName { get; private set; }

    public long? SystemAddress { get; private set; }

    public GalacticCoordinate? StarPosition { get; private set; }

    public long Population { get; private set; }

    public int ExpectedBodyCount { get; private set; }

    public bool HasDiscoveryScan { get; private set; }

    public bool AllBodiesFound { get; private set; }

    public int RawNonBodySignalCount { get; private set; }

    public int? CurrentBodyId { get; private set; }

    public int? LastDetailedBodyId { get; private set; }

    public bool Apply(JournalEventEnvelope journalEvent)
    {
        ArgumentNullException.ThrowIfNull(journalEvent);
        JsonElement root = journalEvent.Payload;

        switch (journalEvent.EventName)
        {
            case "Fileheader":
                isOdyssey = GetBoolean(root, "Odyssey") ?? isOdyssey;
                return true;

            case "LoadGame":
                // Expansion ownership does not change Live galaxy scan rewards.
                return true;

            case "Location":
            case "FSDJump":
            case "CarrierJump":
                ApplySystemLocation(root);
                return true;

            case "FSSDiscoveryScan":
                ApplyDiscoveryScan(root);
                return true;

            case "FSSAllBodiesFound":
                ApplyAllBodiesFound(root);
                return true;

            case "Scan":
                ApplyScan(root);
                return true;

            case "ScanBaryCentre":
                ApplyBarycentreScan(root);
                return true;

            case "SAAScanComplete":
                ApplyDssComplete(root);
                return true;

            case "FSSBodySignals":
            case "SAASignalsFound":
                ApplyBodySignals(root);
                return true;

            case "ScanOrganic":
                ApplyOrganicScan(root);
                return true;

            case "CodexEntry":
                ApplyCodexEntry(root);
                return true;

            case "FSSSignalDiscovered":
                ApplySignalDiscovered(root);
                return true;

            case "ApproachBody":
            case "Touchdown":
            case "SupercruiseExit":
            case "Disembark":
                ApplyBodyContext(root, journalEvent.EventName);
                return true;

            case "StartJump" when string.Equals(GetString(root, "JumpType"), "Hyperspace", StringComparison.Ordinal):
                CurrentBodyId = null;
                return true;

            case "Died":
            case "Resurrect":
                CurrentBodyId = null;
                return true;

            case "Music" when string.Equals(GetString(root, "MusicTrack"), "MainMenu", StringComparison.Ordinal):
                CurrentBodyId = null;
                return true;

            default:
                return false;
        }
    }

    public SystemScanSnapshot CreateSnapshot()
    {
        if (SystemAddress is null)
        {
            return SystemScanSnapshot.Empty;
        }

        SystemScanBodySnapshot[] bodySnapshots = bodies
            .Values.OrderBy(body => body.BodyId)
            .Select(body => body.CreateSnapshot(isOdyssey, SystemName))
            .ToArray();
        int fssBodyCount = 0;
        int asteroidCount = 0;
        int scannedBodyCount = 0;
        int dssCompletedBodyCount = 0;
        long totalScanValue = 0;
        for (int i = 0; i < bodySnapshots.Length; i++)
        {
            SystemScanBodySnapshot body = bodySnapshots[i];
            if (body.CountsTowardFss)
            {
                fssBodyCount++;
            }

            if (body.Kind == SystemBodyKind.Asteroid)
            {
                asteroidCount++;
            }

            if (body.IsScanned)
            {
                scannedBodyCount++;
            }

            if (body.IsDssComplete)
            {
                dssCompletedBodyCount++;
            }

            totalScanValue += body.CurrentScanValue;
        }

        int routineStationCount = 0;
        foreach (SignalState signal in signals.Values)
        {
            routineStationCount += signal.IsRoutineStation ? 1 : 0;
        }

        int nonBodySignalCount = Math.Max(0, RawNonBodySignalCount - asteroidCount - routineStationCount);

        return new SystemScanSnapshot(
            SystemName,
            SystemAddress,
            StarPosition,
            Population,
            ExpectedBodyCount,
            HasDiscoveryScan,
            AllBodiesFound,
            fssBodyCount,
            scannedBodyCount,
            dssCompletedBodyCount,
            totalScanValue,
            RawNonBodySignalCount,
            nonBodySignalCount,
            CurrentBodyId,
            LastDetailedBodyId,
            bodySnapshots
        );
    }

    public bool MergeKnownData(SystemScanSnapshot known, bool includeBiologicalData = true)
    {
        ArgumentNullException.ThrowIfNull(known);
        if (
            SystemAddress is null
            || known.SystemAddress != SystemAddress
            || string.IsNullOrWhiteSpace(known.SystemName)
        )
        {
            return false;
        }

        bool changed = MergeKnownSystemFields(known);
        foreach (SystemScanBodySnapshot source in known.Bodies)
        {
            changed |= MergeKnownBody(source, includeBiologicalData);
        }

        return changed;
    }

    private bool MergeKnownSystemFields(SystemScanSnapshot known)
    {
        bool changed = false;
        if (string.IsNullOrWhiteSpace(SystemName))
        {
            SystemName = known.SystemName;
            changed = true;
        }

        if (StarPosition is null && known.StarPosition is not null)
        {
            StarPosition = known.StarPosition;
            changed = true;
        }

        if (known.ExpectedBodyCount > ExpectedBodyCount)
        {
            ExpectedBodyCount = known.ExpectedBodyCount;
            changed = true;
        }

        if (!HasDiscoveryScan && known.HasDiscoveryScan)
        {
            HasDiscoveryScan = true;
            changed = true;
        }

        if (!AllBodiesFound && known.AllBodiesFound)
        {
            AllBodiesFound = true;
            changed = true;
        }

        return changed;
    }

    private bool MergeKnownBody(SystemScanBodySnapshot source, bool includeBiologicalData)
    {
        if (source.BodyId < 0 || string.IsNullOrWhiteSpace(source.Name))
        {
            return false;
        }

        bool changed = false;
        if (!bodies.TryGetValue(source.BodyId, out BodyState? target))
        {
            target = new BodyState(source.BodyId, source.Name);
            bodies.Add(source.BodyId, target);
            changed = true;
        }
        else if (target.Name == $"Body {source.BodyId}")
        {
            target.Name = source.Name;
            changed = true;
        }

        bool bodyChanged = MergeBody(target, source, includeBiologicalData);
        return changed || bodyChanged;
    }

    public bool SetCurrentBodyFirstFootfall(bool value)
    {
        return CurrentBodyId is { } bodyId && SetBodyFirstFootfall(bodyId, value);
    }

    public bool SetBodyFirstFootfall(int bodyId, bool value)
    {
        if (!bodies.TryGetValue(bodyId, out BodyState? body))
        {
            return false;
        }

        body.IsFirstFootfall = value;
        return true;
    }

    private void ApplySystemLocation(JsonElement root)
    {
        long? address = GetInt64(root, nameof(SystemAddress));
        string? name = GetString(root, "StarSystem") ?? GetString(root, nameof(SystemName));
        if (address is not null)
        {
            SetSystem(address.Value, name);
        }
        else if (!string.IsNullOrWhiteSpace(name))
        {
            SystemName = name;
        }

        Population = GetInt64(root, nameof(Population)) ?? Population;
        StarPosition = GetGalacticCoordinate(root, "StarPos") ?? StarPosition;
        int? bodyId = GetInt32(root, BodyIdProperty);
        if (bodyId is not null && GetString(root, "BodyType") == "Planet")
        {
            CurrentBodyId = bodyId;
        }
        else
        {
            CurrentBodyId = null;
        }
    }

    private void ApplyDiscoveryScan(JsonElement root)
    {
        if (!EnsureSystem(root))
        {
            return;
        }

        HasDiscoveryScan = true;
        ExpectedBodyCount = Math.Max(ExpectedBodyCount, GetInt32(root, "BodyCount") ?? 0);
        RawNonBodySignalCount = Math.Max(RawNonBodySignalCount, GetInt32(root, "NonBodyCount") ?? 0);
    }

    private void ApplyAllBodiesFound(JsonElement root)
    {
        if (!EnsureSystem(root))
        {
            return;
        }

        AllBodiesFound = true;
        ExpectedBodyCount = Math.Max(ExpectedBodyCount, GetInt32(root, "Count") ?? 0);
    }

    private void ApplyScan(JsonElement root)
    {
        if (!EnsureSystem(root))
        {
            return;
        }

        int? bodyId = GetInt32(root, BodyIdProperty);
        if (bodyId is null)
        {
            return;
        }

        BodyState body = GetOrCreateBody(bodyId.Value, GetString(root, BodyNameProperty));
        body.IsScanned = true;
        body.Name = GetString(root, BodyNameProperty) ?? body.Name;
        body.StarClass = GetString(root, "StarType");
        body.PlanetClass = GetString(root, "PlanetClass");
        body.IsLandable = GetBoolean(root, "Landable") ?? false;
        body.Kind = GetBodyKind(body.Name, body.StarClass, body.PlanetClass, body.IsLandable);
        body.IsTerraformable = GetString(root, "TerraformState") == "Terraformable";
        double? planetMass = GetDouble(root, "MassEM");
        body.Mass = planetMass is > 0 ? planetMass.Value : GetDouble(root, "StellarMass") ?? 0;
        body.DistanceFromArrivalLs = GetDouble(root, "DistanceFromArrivalLS") ?? 0;
        body.RadiusMeters = GetDouble(root, "Radius") ?? 0;
        body.SurfaceGravity = GetDouble(root, "SurfaceGravity") ?? 0;
        body.SurfaceTemperature = GetDouble(root, "SurfaceTemperature") ?? 0;
        body.SurfacePressure = GetDouble(root, "SurfacePressure") ?? 0;
        body.SemiMajorAxis = GetDouble(root, "SemiMajorAxis") ?? 0;
        body.AbsoluteMagnitude = GetDouble(root, "AbsoluteMagnitude") ?? 0;
        body.TidalLock = GetBoolean(root, "TidalLock");
        body.Atmosphere = GetString(root, "Atmosphere");
        body.AtmosphereType = GetString(root, "AtmosphereType");
        body.Volcanism = GetString(root, "Volcanism");
        body.WasDiscovered = GetBoolean(root, "WasDiscovered") ?? false;
        body.WasMapped = GetBoolean(root, "WasMapped") ?? false;
        body.WasFootfalled = GetBoolean(root, "WasFootfalled");
        ReadOnlyCollection<SystemBodyParentSnapshot>? parents = ReadParents(root);
        if (parents is not null)
        {
            body.Parents = parents;
            body.HasRingParent = parents.Count > 0 && parents[0].Kind == SystemBodyParentKind.Ring;
        }

        body.AtmosphereComposition = ReadComposition(root, "AtmosphereComposition");
        body.Materials = ReadComposition(root, "Materials");
        body.Rings = ReadRings(root);
        body.ScanSequence = ++scanSequence;

        bool isDetailedPlanet =
            GetString(root, "ScanType") == "Detailed"
            && body.Kind is SystemBodyKind.GasGiant or SystemBodyKind.Planet or SystemBodyKind.LandablePlanet;
        if (isDetailedPlanet && !body.HasRingParent)
        {
            LastDetailedBodyId = body.BodyId;
        }
    }

    private void ApplyBarycentreScan(JsonElement root)
    {
        if (!EnsureSystem(root))
        {
            return;
        }

        int? bodyId = GetInt32(root, BodyIdProperty);
        if (bodyId is null)
        {
            return;
        }

        BodyState body = GetOrCreateBody(bodyId.Value, $"barycentre {bodyId.Value}");
        body.IsScanned = true;
        body.Kind = SystemBodyKind.Barycentre;
        body.SemiMajorAxis = GetDouble(root, "SemiMajorAxis") ?? 0;
        body.Parents = ReadParents(root) ?? body.Parents;
    }

    private void ApplyDssComplete(JsonElement root)
    {
        if (!TryGetBody(root, BodyIdProperty, BodyNameProperty, out BodyState? body))
        {
            return;
        }

        body.IsDssComplete = true;
        body.DssEfficiencyBonus =
            (GetInt32(root, "ProbesUsed") ?? int.MaxValue) <= (GetInt32(root, "EfficiencyTarget") ?? -1);
        CurrentBodyId = body.BodyId;
    }

    private void ApplyBodySignals(JsonElement root)
    {
        if (!TryGetBody(root, BodyIdProperty, BodyNameProperty, out BodyState? body))
        {
            return;
        }

        body.BiologicalSignalCount = Math.Max(body.BiologicalSignalCount, GetSignalCount(root, BiologicalSignal));
        body.GeologicalSignalCount = Math.Max(body.GeologicalSignalCount, GetSignalCount(root, GeologicalSignal));

        if (root.TryGetProperty("Genuses", out JsonElement genuses) && genuses.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement genus in genuses.EnumerateArray())
            {
                string? name = GetString(genus, "Genus");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    OrganismState organism = body.GetOrCreateOrganism(name);
                    organism.GenusLocalized = GetString(genus, "Genus_Localised") ?? organism.GenusLocalized;
                }
            }

            body.BiologicalSignalCount = Math.Max(body.BiologicalSignalCount, body.OrganismCount);
        }
    }

    private void ApplyOrganicScan(JsonElement root)
    {
        if (!TryGetBody(root, "Body", null, out BodyState? body))
        {
            return;
        }

        string? variant = GetString(root, "Variant");
        string? species = GetString(root, "Species");
        ExobiologyReference? reference = bioCatalog.FindByVariant(variant) ?? bioCatalog.FindBySpecies(species);
        string? genus =
            GetString(root, "Genus") ?? (reference is null ? null : ExobiologyReferenceCatalog.GetGenusName(reference));
        if (string.IsNullOrWhiteSpace(genus))
        {
            return;
        }

        OrganismState organism = body.GetOrCreateOrganism(genus, reference?.EntryId, variant, species);
        organism.Genus = genus;
        organism.GenusLocalized = GetString(root, "Genus_Localised") ?? organism.GenusLocalized;
        organism.Species = species ?? organism.Species;
        organism.SpeciesLocalized = GetString(root, "Species_Localised") ?? organism.SpeciesLocalized;
        organism.Variant = variant ?? organism.Variant;
        organism.VariantLocalized = GetString(root, "Variant_Localised") ?? organism.VariantLocalized;
        if (reference is not null)
        {
            organism.EntryId = reference.EntryId;
            organism.Reward = reference.Reward;
        }

        organism.IsScanned = true;
        organism.IsAnalyzed |= GetString(root, "ScanType") == "Analyse";
        body.BiologicalSignalCount = Math.Max(body.BiologicalSignalCount, body.OrganismCount);
    }

    private void ApplyCodexEntry(JsonElement root)
    {
        if (!TryGetBody(root, BodyIdProperty, null, out BodyState? body))
        {
            return;
        }

        string? category = GetString(root, "SubCategory");
        if (category == GeologicalCodexCategory)
        {
            string? name =
                GetString(root, "Name_Localised")
                ?? GetString(root, "Name")
                ?? GetInt64(root, "EntryID")?.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(name))
            {
                body.AddAnalyzedGeologicalSignal(name);
            }

            return;
        }

        if (
            category != OrganicCodexCategory
            || GetString(root, "NearestDestination") is FixedLifeCloud or FixedLifeRing
            || GetDouble(root, "Latitude") is not { } latitude
            || GetDouble(root, "Longitude") is not { } longitude
            || latitude == 0
            || longitude == 0
            || GetInt64(root, "EntryID") is not { } entryId
            || bioCatalog.FindByEntryId(entryId) is not { } reference
        )
        {
            return;
        }

        string genus = ExobiologyReferenceCatalog.GetGenusName(reference);
        OrganismState organism = body.GetOrCreateOrganism(
            genus,
            reference.EntryId,
            reference.VariantName,
            reference.SpeciesName
        );
        organism.Genus = genus;
        organism.GenusLocalized ??=
            body.FindLocalizedGenus(organism, genus) ?? ExobiologyReferenceCatalog.GetGenusDisplayName(reference);
        organism.Species = reference.SpeciesName;
        organism.Variant = reference.VariantName;
        organism.VariantLocalized =
            GetString(root, "Name_Localised") ?? organism.VariantLocalized ?? reference.DisplayName;
        organism.EntryId = reference.EntryId;
        organism.Reward = reference.Reward;
        organism.IsRegionalFirst |= GetBoolean(root, "IsNewEntry") ?? false;
    }

    private void ApplySignalDiscovered(JsonElement root)
    {
        if (!EnsureSystem(root))
        {
            return;
        }

        string? name = GetString(root, "SignalName");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        signals[name] = new SignalState(GetString(root, "SignalType"), GetBoolean(root, "IsStation") ?? false);
    }

    private void ApplyBodyContext(JsonElement root, string eventName)
    {
        if (!TryGetBody(root, BodyIdProperty, "Body", out BodyState? body))
        {
            return;
        }

        CurrentBodyId = body.BodyId;
        if (
            eventName == "Disembark"
            && (GetBoolean(root, "OnPlanet") ?? false)
            && !(GetBoolean(root, "OnStation") ?? false)
            && Population == 0
            && body.WasFootfalled == false
        )
        {
            body.IsFirstFootfall = true;
        }
    }

    private bool TryGetBody(JsonElement root, string bodyIdProperty, string? bodyNameProperty, out BodyState body)
    {
        body = null!;
        if (!EnsureSystem(root))
        {
            return false;
        }

        int? bodyId = GetInt32(root, bodyIdProperty);
        if (bodyId is null)
        {
            return false;
        }

        body = GetOrCreateBody(bodyId.Value, bodyNameProperty is null ? null : GetString(root, bodyNameProperty));
        return true;
    }

    private bool EnsureSystem(JsonElement root)
    {
        long? address = GetInt64(root, nameof(SystemAddress));
        if (address is null)
        {
            return SystemAddress is not null;
        }

        if (SystemAddress is null)
        {
            SetSystem(address.Value, GetString(root, nameof(SystemName)) ?? GetString(root, "StarSystem"));
        }

        return SystemAddress == address;
    }

    private void SetSystem(long address, string? name)
    {
        if (SystemAddress != address)
        {
            SystemAddress = address;
            SystemName = name;
            StarPosition = null;
            Population = 0;
            ExpectedBodyCount = 0;
            HasDiscoveryScan = false;
            AllBodiesFound = false;
            RawNonBodySignalCount = 0;
            CurrentBodyId = null;
            LastDetailedBodyId = null;
            bodies.Clear();
            signals.Clear();
            scanSequence = 0;
            return;
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            SystemName = name;
        }
    }

    private static bool MergeBody(BodyState target, SystemScanBodySnapshot source, bool includeBiologicalData)
    {
        bool changed = MergeBodyClassification(target, source);
        changed |= MergeBodyFlags(target, source);
        changed |= MergeBodyScalars(target, source);
        changed |= MergeBodyCollections(target, source);
        if (includeBiologicalData)
        {
            changed |= MergeBodyOrganisms(target, source);
        }

        return changed;
    }

    private static bool MergeBodyOrganisms(BodyState target, SystemScanBodySnapshot source)
    {
        bool changed = false;
        foreach (SystemOrganismSnapshot sourceOrganism in source.Organisms)
        {
            changed |= MergeKnownOrganism(target, sourceOrganism);
        }

        changed |= SetMaximum(ref target.BiologicalSignalCount, target.OrganismCount);
        return changed;
    }

    private static bool MergeKnownOrganism(BodyState target, SystemOrganismSnapshot sourceOrganism)
    {
        if (string.IsNullOrWhiteSpace(sourceOrganism.Genus))
        {
            return false;
        }

        OrganismState organism = target.GetOrCreateOrganism(
            sourceOrganism.Genus,
            sourceOrganism.EntryId,
            sourceOrganism.Variant,
            sourceOrganism.Species,
            out bool created
        );
        bool changed = created;
        changed |= SetIfMissing(ref organism.GenusLocalized, sourceOrganism.GenusLocalized);
        changed |= SetIfMissing(ref organism.Species, sourceOrganism.Species);
        changed |= SetIfMissing(ref organism.SpeciesLocalized, sourceOrganism.SpeciesLocalized);
        changed |= SetIfMissing(ref organism.Variant, sourceOrganism.Variant);
        changed |= SetIfMissing(ref organism.VariantLocalized, sourceOrganism.VariantLocalized);
        changed |= MergeOrganismScalars(organism, sourceOrganism);
        changed |= SetTrue(ref organism.IsScanned, sourceOrganism.IsScanned);
        changed |= SetTrue(ref organism.IsAnalyzed, sourceOrganism.IsAnalyzed);
        changed |= SetTrue(ref organism.IsRegionalFirst, sourceOrganism.IsRegionalFirst);
        return changed;
    }

    private static bool MergeOrganismScalars(OrganismState organism, SystemOrganismSnapshot sourceOrganism)
    {
        bool changed = false;
        if (organism.EntryId is null && sourceOrganism.EntryId is > 0)
        {
            organism.EntryId = sourceOrganism.EntryId;
            changed = true;
        }

        if (organism.Reward is null && sourceOrganism.Reward is >= 0)
        {
            organism.Reward = sourceOrganism.Reward;
            changed = true;
        }

        return changed;
    }

    private static bool MergeBodyClassification(BodyState target, SystemScanBodySnapshot source)
    {
        bool changed = false;
        if (target.Kind == SystemBodyKind.Unknown && source.Kind != SystemBodyKind.Unknown)
        {
            target.Kind = source.Kind;
            changed = true;
        }
        else if (target.Kind == SystemBodyKind.Planet && source.Kind == SystemBodyKind.LandablePlanet)
        {
            target.Kind = SystemBodyKind.LandablePlanet;
            changed = true;
        }

        changed |= SetIfMissing(ref target.StarClass, source.StarClass);
        changed |= SetIfMissing(ref target.PlanetClass, source.PlanetClass);
        return changed;
    }

    private static bool MergeBodyFlags(BodyState target, SystemScanBodySnapshot source)
    {
        bool changed = false;
        bool hasLiveScan = target.IsScanned;
        changed |= SetTrue(ref target.IsLandable, source.IsLandable);
        changed |= SetTrue(ref target.IsTerraformable, source.IsTerraformable);
        changed |= SetTrue(ref target.IsScanned, source.IsScanned);
        changed |= SetTrue(ref target.IsDssComplete, source.IsDssComplete);
        if (!hasLiveScan)
        {
            changed |= SetTrue(ref target.WasDiscovered, source.WasDiscovered);
            changed |= SetTrue(ref target.WasMapped, source.WasMapped);
        }

        if (target.WasFootfalled is null && source.WasFootfalled is not null)
        {
            target.WasFootfalled = source.WasFootfalled;
            changed = true;
        }
        else if (target.WasFootfalled == false && source.WasFootfalled == true)
        {
            target.WasFootfalled = true;
            changed = true;
        }

        changed |= SetTrue(ref target.IsFirstFootfall, source.IsFirstFootfall);
        changed |= SetTrue(ref target.HasRingParent, source.HasRingParent);
        if (target.TidalLock is null && source.TidalLock is not null)
        {
            target.TidalLock = source.TidalLock;
            changed = true;
        }

        return changed;
    }

    private static bool MergeBodyScalars(BodyState target, SystemScanBodySnapshot source)
    {
        bool changed = SetIfZero(ref target.Mass, source.Mass);
        changed |= SetIfZero(ref target.DistanceFromArrivalLs, source.DistanceFromArrivalLs);
        changed |= SetIfZero(ref target.RadiusMeters, source.RadiusMeters);
        changed |= SetIfZero(ref target.SurfaceGravity, source.SurfaceGravity);
        changed |= SetIfZero(ref target.SurfaceTemperature, source.SurfaceTemperature);
        changed |= SetIfZero(ref target.SurfacePressure, source.SurfacePressure);
        changed |= SetIfZero(ref target.SemiMajorAxis, source.SemiMajorAxis);
        changed |= SetIfZero(ref target.AbsoluteMagnitude, source.AbsoluteMagnitude);
        changed |= SetIfMissing(ref target.Atmosphere, source.Atmosphere, allowEmpty: true);
        changed |= SetIfMissing(ref target.AtmosphereType, source.AtmosphereType);
        changed |= SetIfMissing(ref target.Volcanism, source.Volcanism, allowEmpty: true);
        changed |= SetMaximum(ref target.BiologicalSignalCount, source.BiologicalSignalCount);
        changed |= SetMaximum(ref target.GeologicalSignalCount, source.GeologicalSignalCount);
        return changed;
    }

    private static bool MergeBodyCollections(BodyState target, SystemScanBodySnapshot source)
    {
        bool changed = MergeDictionary(ref target.AtmosphereComposition, source.AtmosphereComposition);
        changed |= MergeDictionary(ref target.Materials, source.Materials);
        changed |= MergeRings(target, source.Rings);
        if (target.Parents.Count == 0 && source.Parents.Count > 0)
        {
            target.Parents = Array.AsReadOnly(source.Parents.ToArray());
            target.HasRingParent = source.Parents[0].Kind == SystemBodyParentKind.Ring;
            changed = true;
        }

        foreach (string signal in source.AnalyzedGeologicalSignals)
        {
            changed |= target.AddAnalyzedGeologicalSignal(signal);
        }

        return changed;
    }

    private static bool MergeDictionary(
        ref IReadOnlyDictionary<string, double> target,
        IReadOnlyDictionary<string, double> source
    )
    {
        if (source.Count == 0)
        {
            return false;
        }

        var merged = new Dictionary<string, double>(target, StringComparer.OrdinalIgnoreCase);
        bool changed = false;
        foreach (KeyValuePair<string, double> pair in source)
        {
            changed |= merged.TryAdd(pair.Key, pair.Value);
        }

        if (changed)
        {
            target = merged.AsReadOnly();
        }

        return changed;
    }

    private static bool MergeRings(BodyState target, IReadOnlyList<SystemRingSnapshot> source)
    {
        if (source.Count == 0)
        {
            return false;
        }

        var rings = target.Rings.ToList();
        bool changed = false;
        foreach (SystemRingSnapshot ring in source)
        {
            int index = rings.FindIndex(existing =>
                string.Equals(existing.Name, ring.Name, StringComparison.OrdinalIgnoreCase)
            );
            if (index < 0)
            {
                rings.Add(ring);
                changed = true;
                continue;
            }

            SystemRingSnapshot existing = rings[index];
            SystemRingSnapshot merged = existing with
            {
                RingClass = existing.RingClass ?? ring.RingClass,
                InnerRadius = existing.InnerRadius == 0 ? ring.InnerRadius : existing.InnerRadius,
                OuterRadius = existing.OuterRadius == 0 ? ring.OuterRadius : existing.OuterRadius,
            };
            if (merged != existing)
            {
                rings[index] = merged;
                changed = true;
            }
        }

        if (changed)
        {
            target.Rings = Array.AsReadOnly(rings.ToArray());
        }

        return changed;
    }

    private static bool SetIfMissing(ref string? target, string? source, bool allowEmpty = false)
    {
        if (target is not null || source is null || !allowEmpty && string.IsNullOrWhiteSpace(source))
        {
            return false;
        }

        target = source;
        return true;
    }

    private static bool SetIfZero(ref double target, double source)
    {
        if (target != 0 || source == 0 || !double.IsFinite(source))
        {
            return false;
        }

        target = source;
        return true;
    }

    private static bool SetMaximum(ref int target, int source)
    {
        if (source <= target)
        {
            return false;
        }

        target = source;
        return true;
    }

    private static bool SetTrue(ref bool target, bool source)
    {
        if (target || !source)
        {
            return false;
        }

        target = true;
        return true;
    }

    private BodyState GetOrCreateBody(int bodyId, string? name)
    {
        if (!bodies.TryGetValue(bodyId, out BodyState? body))
        {
            body = new BodyState(bodyId, name ?? $"Body {bodyId}");
            bodies[bodyId] = body;
        }
        else if (!string.IsNullOrWhiteSpace(name))
        {
            body.Name = name;
        }

        return body;
    }

    private static SystemBodyKind GetBodyKind(string name, string? starClass, string? planetClass, bool isLandable)
    {
        if (isLandable)
        {
            return SystemBodyKind.LandablePlanet;
        }

        if (!string.IsNullOrWhiteSpace(starClass))
        {
            return SystemBodyKind.Star;
        }

        if (name.Contains("cluster", StringComparison.OrdinalIgnoreCase))
        {
            return SystemBodyKind.Asteroid;
        }

        if (name.EndsWith("Ring", StringComparison.OrdinalIgnoreCase))
        {
            return SystemBodyKind.Ring;
        }

        if (string.IsNullOrWhiteSpace(planetClass))
        {
            return SystemBodyKind.Barycentre;
        }

        return planetClass.Contains("giant", StringComparison.OrdinalIgnoreCase)
            ? SystemBodyKind.GasGiant
            : SystemBodyKind.Planet;
    }

    private static int GetSignalCount(JsonElement root, string type)
    {
        if (
            !root.TryGetProperty("Signals", out JsonElement signalsElement)
            || signalsElement.ValueKind != JsonValueKind.Array
        )
        {
            return 0;
        }

        foreach (JsonElement signal in signalsElement.EnumerateArray())
        {
            if (GetString(signal, "Type") != type)
            {
                continue;
            }

            return GetInt32(signal, "Count") ?? 0;
        }

        return 0;
    }

    private static IReadOnlyDictionary<string, double> ReadComposition(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement values) || values.ValueKind != JsonValueKind.Array)
        {
            return EmptyComposition;
        }

        Dictionary<string, double>? result = null;
        foreach (JsonElement value in values.EnumerateArray())
        {
            string? name = GetString(value, "Name");
            double? percent = GetDouble(value, "Percent");
            if (!string.IsNullOrWhiteSpace(name) && percent is not null)
            {
                result ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                result[name] = percent.Value;
            }
        }

        return result is null ? EmptyComposition : result.AsReadOnly();
    }

    private static ReadOnlyCollection<SystemRingSnapshot> ReadRings(JsonElement root)
    {
        if (!root.TryGetProperty("Rings", out JsonElement rings) || rings.ValueKind != JsonValueKind.Array)
        {
            return ReadOnlyCollection<SystemRingSnapshot>.Empty;
        }

        int count = rings.GetArrayLength();
        if (count == 0)
        {
            return ReadOnlyCollection<SystemRingSnapshot>.Empty;
        }

        var result = new SystemRingSnapshot[count];
        int index = 0;
        foreach (JsonElement ring in rings.EnumerateArray())
        {
            result[index++] = new SystemRingSnapshot(
                GetString(ring, "Name") ?? "Ring",
                GetString(ring, "RingClass"),
                GetDouble(ring, "InnerRad") ?? 0,
                GetDouble(ring, "OuterRad") ?? 0
            );
        }

        return Array.AsReadOnly(result);
    }

    private static ReadOnlyCollection<SystemBodyParentSnapshot>? ReadParents(JsonElement root)
    {
        if (!root.TryGetProperty("Parents", out JsonElement parents) || parents.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        int count = parents.GetArrayLength();
        if (count == 0)
        {
            return ReadOnlyCollection<SystemBodyParentSnapshot>.Empty;
        }

        var result = new List<SystemBodyParentSnapshot>(count);
        foreach (JsonElement parent in parents.EnumerateArray())
        {
            if (parent.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            JsonProperty entry = parent.EnumerateObject().FirstOrDefault();
            if (
                entry.Value.ValueKind != JsonValueKind.Number
                || !entry.Value.TryGetInt32(out int bodyId)
                || !Enum.TryParse<SystemBodyParentKind>(entry.Name, ignoreCase: false, out SystemBodyParentKind kind)
            )
            {
                continue;
            }

            result.Add(new SystemBodyParentSnapshot(kind, bodyId));
        }

        return result.Count == 0
            ? ReadOnlyCollection<SystemBodyParentSnapshot>.Empty
            : Array.AsReadOnly(result.ToArray());
    }

    private static string? GetString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static bool? GetBoolean(JsonElement root, string propertyName)
    {
        return
            root.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
    }

    private static GalacticCoordinate? GetGalacticCoordinate(JsonElement root, string propertyName)
    {
        if (
            !root.TryGetProperty(propertyName, out JsonElement value)
            || value.ValueKind != JsonValueKind.Array
            || value.GetArrayLength() < 3
        )
        {
            return null;
        }

        double x = 0;
        double y = 0;
        double z = 0;
        int index = 0;
        foreach (JsonElement coordinate in value.EnumerateArray())
        {
            if (
                coordinate.ValueKind != JsonValueKind.Number
                || !coordinate.TryGetDouble(out double number)
                || !double.IsFinite(number)
            )
            {
                return null;
            }

            if (index == 0)
            {
                x = number;
            }
            else if (index == 1)
            {
                y = number;
            }
            else
            {
                z = number;
                break;
            }

            index++;
        }

        return new GalacticCoordinate(x, y, z);
    }

    private static double? GetDouble(JsonElement root, string propertyName)
    {
        return
            root.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out double number)
            ? number
            : null;
    }

    private static long? GetInt64(JsonElement root, string propertyName)
    {
        return
            root.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out long number)
            ? number
            : null;
    }

    private static int? GetInt32(JsonElement root, string propertyName)
    {
        return
            root.TryGetProperty(propertyName, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int number)
            ? number
            : null;
    }

    private sealed class BodyState(int bodyId, string name)
    {
        public int BodyId { get; } = bodyId;

        public string Name = name;

        public SystemBodyKind Kind;

        public string? StarClass;

        public string? PlanetClass;

        public bool IsLandable;

        public bool IsTerraformable;

        public bool IsScanned;

        public bool IsDssComplete;

        public bool DssEfficiencyBonus;

        public bool WasDiscovered;

        public bool WasMapped;

        public bool? WasFootfalled;

        public bool IsFirstFootfall;

        public bool HasRingParent;

        public bool? TidalLock;

        public double Mass;

        public double DistanceFromArrivalLs;

        public double RadiusMeters;

        public double SurfaceGravity;

        public double SurfaceTemperature;

        public double SurfacePressure;

        public double SemiMajorAxis;

        public double AbsoluteMagnitude;

        public string? Atmosphere;

        public string? AtmosphereType;

        public string? Volcanism;

        public int BiologicalSignalCount;

        public int GeologicalSignalCount;

        public long ScanSequence;

        public IReadOnlyDictionary<string, double> AtmosphereComposition = EmptyComposition;

        public IReadOnlyDictionary<string, double> Materials = EmptyComposition;

        public IReadOnlyList<SystemRingSnapshot> Rings = ReadOnlyCollection<SystemRingSnapshot>.Empty;

        public IReadOnlyList<SystemBodyParentSnapshot> Parents = ReadOnlyCollection<SystemBodyParentSnapshot>.Empty;

        private List<OrganismState>? organisms;

        private HashSet<string>? analyzedGeologicalSignals;

        public int OrganismCount => organisms?.Count ?? 0;

        public bool AddAnalyzedGeologicalSignal(string name)
        {
            analyzedGeologicalSignals ??= new HashSet<string>(StringComparer.Ordinal);
            return analyzedGeologicalSignals.Add(name);
        }

        public string? FindLocalizedGenus(OrganismState exclude, string genus)
        {
            if (organisms is null)
            {
                return null;
            }

            for (int i = 0; i < organisms.Count; i++)
            {
                OrganismState candidate = organisms[i];
                if (
                    !ReferenceEquals(candidate, exclude)
                    && string.Equals(candidate.Genus, genus, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(candidate.GenusLocalized)
                )
                {
                    return candidate.GenusLocalized;
                }
            }

            return null;
        }

        public SystemScanBodySnapshot CreateSnapshot(bool isOdyssey, string? systemName)
        {
            string? bodyClass = Kind == SystemBodyKind.Star ? StarClass : PlanetClass;
            int scanValue = IsScanned
                ? ExplorationValueCalculator.Calculate(
                    new ExplorationValueRequest
                    {
                        BodyClass = bodyClass,
                        IsTerraformable = IsTerraformable,
                        Mass = Mass,
                        IsFirstDiscoverer = !WasDiscovered,
                        IsMapped = false,
                        IsFirstMapped = !WasMapped,
                        IsOdyssey = isOdyssey,
                        WithEfficiencyBonus = false,
                    }
                )
                : 0;
            int mappedValue =
                IsScanned && Kind != SystemBodyKind.Star
                    ? ExplorationValueCalculator.Calculate(
                        new ExplorationValueRequest
                        {
                            BodyClass = bodyClass,
                            IsTerraformable = IsTerraformable,
                            Mass = Mass,
                            IsFirstDiscoverer = !WasDiscovered,
                            IsMapped = true,
                            IsFirstMapped = !WasMapped,
                            IsOdyssey = isOdyssey,
                            WithEfficiencyBonus = true,
                        }
                    )
                    : scanValue;
            int currentValue = IsDssComplete
                ? ExplorationValueCalculator.Calculate(
                    new ExplorationValueRequest
                    {
                        BodyClass = bodyClass,
                        IsTerraformable = IsTerraformable,
                        Mass = Mass,
                        IsFirstDiscoverer = !WasDiscovered,
                        IsMapped = true,
                        IsFirstMapped = !WasMapped,
                        IsOdyssey = isOdyssey,
                        WithEfficiencyBonus = DssEfficiencyBonus,
                    }
                )
                : scanValue;

            int analyzedBiologicalCount = 0;
            SystemOrganismSnapshot[] organismSnapshots;
            if (organisms is { Count: > 0 })
            {
                for (int i = 0; i < organisms.Count; i++)
                {
                    if (organisms[i].IsAnalyzed)
                    {
                        analyzedBiologicalCount++;
                    }
                }

                organismSnapshots = organisms
                    .OrderBy(organism => organism.Genus, StringComparer.Ordinal)
                    .ThenBy(organism => organism.EntryId ?? long.MaxValue)
                    .ThenBy(organism => organism.Variant, StringComparer.Ordinal)
                    .ThenBy(organism => organism.Species, StringComparer.Ordinal)
                    .Select(organism => organism.CreateSnapshot())
                    .ToArray();
            }
            else
            {
                organismSnapshots = [];
            }

            int analyzedGeologicalCount = analyzedGeologicalSignals?.Count ?? 0;
            string[] geologicalSnapshots =
                analyzedGeologicalCount > 0
                    ? analyzedGeologicalSignals!.OrderBy(name => name, StringComparer.Ordinal).ToArray()
                    : [];

            return new SystemScanBodySnapshot(
                BodyId,
                Name,
                GetShortName(Name, systemName),
                Kind,
                StarClass,
                PlanetClass,
                IsLandable,
                IsTerraformable,
                IsScanned,
                IsDssComplete,
                WasDiscovered,
                WasMapped,
                WasFootfalled,
                IsFirstFootfall,
                HasRingParent,
                TidalLock,
                Mass,
                DistanceFromArrivalLs,
                RadiusMeters,
                SurfaceGravity,
                SurfaceTemperature,
                SurfacePressure,
                SemiMajorAxis,
                AbsoluteMagnitude,
                Atmosphere,
                AtmosphereType,
                Volcanism,
                BiologicalSignalCount,
                Math.Min(BiologicalSignalCount, analyzedBiologicalCount),
                GeologicalSignalCount,
                Math.Min(GeologicalSignalCount, analyzedGeologicalCount),
                scanValue,
                mappedValue,
                currentValue,
                ScanSequence,
                AtmosphereComposition,
                Materials,
                Rings,
                Parents,
                organismSnapshots,
                geologicalSnapshots
            );
        }

        public OrganismState GetOrCreateOrganism(string genus)
        {
            return GetOrCreateOrganism(genus, entryId: null, variant: null, species: null, out _);
        }

        public OrganismState GetOrCreateOrganism(string genus, long? entryId, string? variant, string? species)
        {
            return GetOrCreateOrganism(genus, entryId, variant, species, out _);
        }

        public OrganismState GetOrCreateOrganism(
            string genus,
            long? entryId,
            string? variant,
            string? species,
            out bool created
        )
        {
            OrganismState? organism = FindOrganism(genus, entryId, variant, species);
            if (organism is not null)
            {
                created = false;
                return organism;
            }

            organism = new OrganismState(genus);
            organisms ??= [];
            organisms.Add(organism);
            created = true;
            return organism;
        }

        private OrganismState? FindOrganism(string genus, long? entryId, string? variant, string? species)
        {
            if (organisms is not { Count: > 0 })
            {
                return null;
            }

            return OrganismIdentityMatcher.FindBestMatch(
                organisms,
                new OrganismIdentity(genus, entryId, variant, species),
                organism => new OrganismIdentity(organism.Genus, organism.EntryId, organism.Variant, organism.Species)
            );
        }

        private static string GetShortName(string bodyName, string? systemName)
        {
            string shortName =
                !string.IsNullOrWhiteSpace(systemName) && bodyName.StartsWith(systemName, StringComparison.Ordinal)
                    ? bodyName[systemName.Length..]
                    : bodyName;
            return string.IsNullOrWhiteSpace(shortName)
                ? bodyName
                : shortName.Replace(" ", string.Empty, StringComparison.Ordinal);
        }
    }

    private sealed class OrganismState(string genus)
    {
        public string Genus { get; set; } = genus;

        public string? GenusLocalized;

        public string? Species;

        public string? SpeciesLocalized;

        public string? Variant;

        public string? VariantLocalized;

        public long? EntryId;

        public long? Reward;

        public bool IsScanned;

        public bool IsAnalyzed;

        public bool IsRegionalFirst;

        public SystemOrganismSnapshot CreateSnapshot()
        {
            return new SystemOrganismSnapshot(
                Genus,
                GenusLocalized,
                Species,
                SpeciesLocalized,
                Variant,
                VariantLocalized,
                EntryId,
                Reward,
                IsScanned,
                IsAnalyzed,
                IsRegionalFirst
            );
        }
    }

    private sealed record SignalState(string? SignalType, bool IsStation)
    {
        public bool IsRoutineStation => IsStation || SignalType is "Outpost" or "NavBeacon";
    }
}

public sealed record SystemScanSnapshot(
    string? SystemName,
    long? SystemAddress,
    GalacticCoordinate? StarPosition,
    long Population,
    int ExpectedBodyCount,
    bool HasDiscoveryScan,
    bool AllBodiesFound,
    int FssBodyCount,
    int ScannedBodyCount,
    int DssCompletedBodyCount,
    long CurrentScanValue,
    int RawNonBodySignalCount,
    int NonBodySignalCount,
    int? CurrentBodyId,
    int? LastDetailedBodyId,
    IReadOnlyList<SystemScanBodySnapshot> Bodies
)
{
    public static SystemScanSnapshot Empty { get; } =
        new(null, null, null, 0, 0, false, false, 0, 0, 0, 0, 0, 0, null, null, []);

    public bool IsFssComplete => ExpectedBodyCount > 0 && FssBodyCount >= ExpectedBodyCount;

    public int BiologicalSignalsRemaining =>
        Bodies.Sum(body => Math.Max(0, body.BiologicalSignalCount - body.AnalyzedBiologicalSignalCount));
}

public sealed record SystemScanBodySnapshot(
    int BodyId,
    string Name,
    string ShortName,
    SystemBodyKind Kind,
    string? StarClass,
    string? PlanetClass,
    bool IsLandable,
    bool IsTerraformable,
    bool IsScanned,
    bool IsDssComplete,
    bool WasDiscovered,
    bool WasMapped,
    bool? WasFootfalled,
    bool IsFirstFootfall,
    bool HasRingParent,
    bool? TidalLock,
    double Mass,
    double DistanceFromArrivalLs,
    double RadiusMeters,
    double SurfaceGravity,
    double SurfaceTemperature,
    double SurfacePressure,
    double SemiMajorAxis,
    double AbsoluteMagnitude,
    string? Atmosphere,
    string? AtmosphereType,
    string? Volcanism,
    int BiologicalSignalCount,
    int AnalyzedBiologicalSignalCount,
    int GeologicalSignalCount,
    int AnalyzedGeologicalSignalCount,
    int ScanValue,
    int EstimatedMappedValue,
    int CurrentScanValue,
    long ScanSequence,
    IReadOnlyDictionary<string, double> AtmosphereComposition,
    IReadOnlyDictionary<string, double> Materials,
    IReadOnlyList<SystemRingSnapshot> Rings,
    IReadOnlyList<SystemBodyParentSnapshot> Parents,
    IReadOnlyList<SystemOrganismSnapshot> Organisms,
    IReadOnlyList<string> AnalyzedGeologicalSignals
)
{
    public bool CountsTowardFss =>
        Kind
            is SystemBodyKind.Star
                or SystemBodyKind.GasGiant
                or SystemBodyKind.Planet
                or SystemBodyKind.LandablePlanet;

    public bool IsMappable => Kind is SystemBodyKind.GasGiant or SystemBodyKind.Planet or SystemBodyKind.LandablePlanet;

    public bool IsEarthLike => PlanetClass?.StartsWith("Earth", StringComparison.Ordinal) == true;
}

public sealed record SystemOrganismSnapshot(
    string Genus,
    string? GenusLocalized,
    string? Species,
    string? SpeciesLocalized,
    string? Variant,
    string? VariantLocalized,
    long? EntryId,
    long? Reward,
    bool IsScanned,
    bool IsAnalyzed,
    bool IsRegionalFirst
);

public sealed record SystemRingSnapshot(string Name, string? RingClass, double InnerRadius, double OuterRadius);

public sealed record SystemBodyParentSnapshot(SystemBodyParentKind Kind, int BodyId);

public enum SystemBodyParentKind
{
    Null,
    Star,
    Planet,
    Ring,
    Asteroid,
}

public enum SystemBodyKind
{
    Unknown,
    Star,
    GasGiant,
    Planet,
    LandablePlanet,
    Asteroid,
    Ring,
    Barycentre,
}
