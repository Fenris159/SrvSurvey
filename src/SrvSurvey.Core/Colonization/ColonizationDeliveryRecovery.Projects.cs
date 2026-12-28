using System.Text.Json;
using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Colonization;

public sealed partial class ColonizationDeliveryRecovery
{
    private const string LegacyTellusBuildType = "tellus";
    private static readonly TimeSpan ProjectLocationCacheTtl = TimeSpan.FromSeconds(4);
    private static readonly ColonizationBuildCatalog LegacyBuildCatalog = ColonizationBuildCatalog.LoadEmbedded();

    private readonly Dictionary<string, string> confirmedLegacyTellusBuildTypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> pendingLegacyTellusServerMigrations = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> depotConfirmedLegacyTellusBuildIds = new(StringComparer.OrdinalIgnoreCase);

    private bool pendingBuildTypeMigrationsDirty;
    private string? lastDepotPatchPayloadSignature;
    private (long SystemAddress, long MarketId, ColonizationProject Project, long MonotonicTicks)? projectLocationCache;

    /// <summary>Loads a docked construction project and repairs reliable body metadata independently of faction changes.</summary>
    private async Task<IReadOnlyList<ColonizationDeliveryNotice>> SynchronizeDockedProjectAsync(
        JournalEventEnvelope journalEvent,
        CancellationToken cancellationToken = default
    )
    {
        var parser = new ColonizationConstructionState();
        if (!parser.Apply(journalEvent) || parser.CurrentDock is not { IsConstructionSite: true } dock)
        {
            return [];
        }

        int version = profileVersion;
        ColonizationProjectLookup lookup = await FindOrLoadProjectAsync(
            dock.SystemAddress,
            dock.MarketId,
            cancellationToken: cancellationToken
        );
        ColonizationProject? project = lookup.Project;
        if (project is null || version != profileVersion)
        {
            return [];
        }

        bool isUntracked = !lookup.LinkedCommander && localUntrackedProject?.BuildId == project.BuildId;
        ColonizationDeliveryNotice? loadNotice = null;
        if (lookup.LinkedCommander)
        {
            loadNotice = new(ColonizationDeliveryNoticeKind.ProjectLinked, project.BuildName);
        }
        else if (isUntracked)
        {
            loadNotice = new(ColonizationDeliveryNoticeKind.UntrackedProjectLoaded, project.BuildName);
        }

        ColonizationProjectUpdate? update = isUntracked ? null : CreateDockMetadataUpdate(project, dock, journalEvent);
        if (update is null)
        {
            return Notices(loadNotice);
        }
        ColonizationProject updated = await client.UpdateProjectAsync(update, apiKey, cancellationToken);
        if (version != profileVersion)
        {
            return [];
        }
        updated = await ClearPhantomCommoditiesAsync(updated, cancellationToken: cancellationToken);
        if (version != profileVersion)
        {
            return [];
        }
        UpsertProject(updated);
        return Notices(loadNotice, new(ColonizationDeliveryNoticeKind.ProjectMetadataUpdated, updated.BuildName));
    }

    /// <summary>Builds a minimal faction/body patch from reliable dock metadata, preserving unknown fields.</summary>
    private ColonizationProjectUpdate? CreateDockMetadataUpdate(
        ColonizationProject project,
        ColonizationDockingSnapshot dock,
        JournalEventEnvelope journalEvent
    )
    {
        bool factionChanged = !string.IsNullOrWhiteSpace(dock.FactionName) && dock.FactionName != project.FactionName;
        (int? bodyId, string? bodyName) = ResolveDockBody(dock, journalEvent);
        bool bodyChanged =
            bodyId is >= 0
            && (project.BodyNumber != bodyId || (!string.IsNullOrWhiteSpace(bodyName) && project.BodyName != bodyName));
        if (!factionChanged && !bodyChanged)
        {
            return null;
        }
        return new ColonizationProjectUpdate
        {
            BuildId = project.BuildId,
            FactionName = factionChanged ? dock.FactionName : null,
            BodyNumber = bodyChanged ? bodyId : null,
            BodyName = bodyChanged && !string.IsNullOrWhiteSpace(bodyName) ? bodyName : null,
        };
    }

    /// <summary>Uses an event's own body first, falling back only to a body known for the current commander and system.</summary>
    private (int? BodyId, string? BodyName) ResolveDockBody(
        ColonizationDockingSnapshot dock,
        JournalEventEnvelope journalEvent
    )
    {
        if (currentSystemAddress != dock.SystemAddress)
        {
            return (null, null);
        }
        if (ColonizationBodyJournal.ReadBodyId(journalEvent.Payload) is >= 0 and var bodyId)
        {
            return (bodyId, ColonizationBodyJournal.ReadBodyName(journalEvent.Payload));
        }
        return string.Equals(currentBodyCommanderName, commanderName, StringComparison.OrdinalIgnoreCase)
            ? (currentBodyId, currentBodyName)
            : (null, null);
    }

    /// <summary>Retains the originating delivery before uploading and reconciles remaining requirements after acknowledgement.</summary>
    private async Task<IReadOnlyList<ColonizationDeliveryNotice>> SynchronizeContributionAsync(
        JournalEventEnvelope journalEvent,
        CancellationToken cancellationToken = default
    )
    {
        long? marketId = GetJournalInt64(journalEvent.Payload, "MarketID");
        Dictionary<string, int> contributions = ReadJournalContributions(journalEvent.Payload);
        if (marketId is not > 0 || contributions.Count == 0)
        {
            return [];
        }

        int version = profileVersion;
        ColonizationDockingSnapshot? dock = GetJournalDock(journalEvent);
        ColonizationProject? project = (
            await FindOrLoadProjectAsync(
                dock?.MarketId == marketId ? dock.SystemAddress : currentSystemAddress,
                marketId.Value,
                cancellationToken: cancellationToken
            )
        ).Project;
        if (version != profileVersion)
        {
            return [];
        }
        if (project is null)
        {
            return [new(ColonizationDeliveryNoticeKind.ContributionProjectUnknown)];
        }

        string eventId = journalEvent.RawJson;
        string owner = RecoveryOwner;
        if (pendingContributions.Exists(item => item.Owner == owner && item.EventId == eventId))
        {
            return [new(ColonizationDeliveryNoticeKind.ContributionAlreadyRetained)];
        }
        var pending = new ColonizationPendingContribution(
            owner,
            project.BuildId,
            commanderName!,
            contributions,
            eventId,
            false,
            CreateContributionRequirements(project, contributions, journalEvent)
        );
        pendingContributions.Add(pending);
        contributionsInFlight.Add((owner, eventId));
        try
        {
            ColonizationPendingContribution? acknowledged = await SendContributionCreditAsync(
                pending,
                cancellationToken
            );
            if (acknowledged is null)
            {
                return
                [
                    new(ColonizationDeliveryNoticeKind.ContributionRecoveryNotSaved, Detail: contributionSaveFailure),
                ];
            }
            if (version != profileVersion)
            {
                return [];
            }
            ColonizationDeliveryNotice? remainingNotice;
            try
            {
                remainingNotice = await RecoverContributionRequirementsAsync(acknowledged, cancellationToken);
            }
            catch (Exception exception)
                when (exception is HttpRequestException or InvalidDataException or TaskCanceledException)
            {
                remainingNotice = new(
                    ColonizationDeliveryNoticeKind.ContributionRequirementsPendingFailed,
                    Detail: exception.Message
                );
            }
            return Notices(
                new(
                    ColonizationDeliveryNoticeKind.ContributionPublished,
                    project.BuildName,
                    Count: contributions.Values.Sum(value => (long)value)
                ),
                remainingNotice
            );
        }
        finally
        {
            contributionsInFlight.Remove((owner, eventId));
            observer.PendingContributionsChanged();
        }
    }

    /// <summary>
    /// Synchronizes live depot events, handling completion independently of remaining-cargo updates.
    /// </summary>
    private async Task<ColonizationDeliveryNotice?> SynchronizeDepotAsync(
        JournalEventEnvelope journalEvent,
        CancellationToken cancellationToken = default
    )
    {
        var parser = new ColonizationConstructionState();
        if (!parser.Apply(journalEvent) || parser.CurrentDepot is not { } depot)
        {
            return null;
        }

        int version = profileVersion;
        ColonizationDockingSnapshot? dock = constructionState.CurrentDock;
        ColonizationProject? project = (
            await FindOrLoadProjectAsync(
                dock?.MarketId == depot.MarketId ? dock.SystemAddress : currentSystemAddress,
                depot.MarketId,
                cancellationToken: cancellationToken
            )
        ).Project;
        if (version != profileVersion)
        {
            return null;
        }
        if (project is null)
        {
            return new(ColonizationDeliveryNoticeKind.DepotProjectUnknown);
        }

        if (depot.IsComplete)
        {
            return await MarkProjectCompleteAsync(project, cancellationToken, depot);
        }

        Dictionary<string, int> remaining = ToRemainingCommodities(depot);
        long maximumRequiredLong = depot.Resources.Sum(resource => (long)resource.RequiredAmount);
        if (maximumRequiredLong > int.MaxValue)
        {
            return new(ColonizationDeliveryNoticeKind.RequirementsAboveSupportedTotal);
        }

        int maximumRequired = (int)maximumRequiredLong;
        bool requiresUpdate =
            project.MaximumRequired != maximumRequired
            || !DictionariesEqual(project.Commodities, remaining)
            || depot.IsFailed
            || ResolveLegacyTellusServerMigrationBuildType(project, depot) is not null;
        if (!requiresUpdate)
        {
            return null;
        }

        return await PublishProjectRemainingAsync(
            project,
            depot,
            remaining,
            force: false,
            cancellationToken: cancellationToken
        );
    }

    /// <summary>Marks a completed depot's project complete once, leaving later depot events free to retry a failure.</summary>
    private async Task<ColonizationDeliveryNotice?> MarkProjectCompleteAsync(
        ColonizationProject project,
        CancellationToken cancellationToken,
        ColonizationConstructionDepotSnapshot? depot = null
    )
    {
        if (project.IsComplete)
        {
            return null;
        }

        int version = profileVersion;
        string? migratedBuildType = ResolveLegacyTellusServerMigrationBuildType(project, depot);
        if (migratedBuildType is not null)
        {
            await TryMigrateLegacyTellusBuildTypeBeforeCompletionAsync(project, migratedBuildType, cancellationToken);
            if (version != profileVersion)
            {
                return null;
            }
        }

        await client.MarkProjectCompleteAsync(project.BuildId, apiKey, cancellationToken);
        if (version != profileVersion)
        {
            return null;
        }
        string completedBuildType = ResolveCompletedLegacyTellusBuildType(project, migratedBuildType);
        UpsertProject(
            project with
            {
                BuildType = completedBuildType,
                IsComplete = true,
                RemainingRequired = 0,
                Commodities = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
            }
        );
        InvalidateProjectLocationCache();
        return new(ColonizationDeliveryNoticeKind.ProjectMarkedComplete, project.BuildName);
    }

    /// <summary>Patches only remaining commodity requirements using the initiating cancellation token.</summary>
    private async Task<ColonizationDeliveryNotice?> PublishProjectRemainingAsync(
        ColonizationProject project,
        ColonizationConstructionDepotSnapshot? depot,
        Dictionary<string, int> remaining,
        bool force,
        CancellationToken cancellationToken = default
    )
    {
        remaining = ColonizationCommodityMaps.NormalizeNeedMap(remaining);
        int? maximumRequired = depot is null
            ? project.MaximumRequired
            : checked((int)depot.Resources.Sum(resource => (long)resource.RequiredAmount));
        string? migratedBuildType = ResolveLegacyTellusServerMigrationBuildType(project, depot);
        if (
            !force
            && migratedBuildType is null
            && project.MaximumRequired == maximumRequired
            && DictionariesEqual(project.Commodities, remaining)
            && depot is not { IsFailed: true }
        )
        {
            return null;
        }

        string signature = CreateDepotPatchSignature(
            project.BuildId,
            maximumRequired,
            remaining,
            depot,
            migratedBuildType
        );
        if (!force && string.Equals(signature, lastDepotPatchPayloadSignature, StringComparison.Ordinal))
        {
            return null;
        }

        string owner = RecoveryOwner;
        int version = profileVersion;
        await ClearPhantomCommoditiesAsync(project, cancellationToken: cancellationToken);
        if (version != profileVersion)
        {
            return null;
        }

        ColonizationProject updated = await client.UpdateProjectAsync(
            new ColonizationProjectUpdate
            {
                BuildId = project.BuildId,
                BuildType = migratedBuildType,
                MaximumRequired = maximumRequired,
                Commodities = remaining,
                ConstructionDepot = depot is null ? null : ColonizationConstructionDepotPayload.FromSnapshot(depot),
            },
            apiKey,
            cancellationToken
        );
        if (version != profileVersion)
        {
            return null;
        }
        updated = ApplyLegacyTellusMigrationResponse(owner, project.BuildId, updated, migratedBuildType);
        updated = await ClearPhantomCommoditiesAsync(updated, cancellationToken: cancellationToken);
        if (version != profileVersion)
        {
            return null;
        }
        UpsertProject(updated);
        lastDepotPatchPayloadSignature = signature;
        InvalidateProjectLocationCache();
        return new(
            force
                ? ColonizationDeliveryNoticeKind.RemainingUpdatedAfterContribution
                : ColonizationDeliveryNoticeKind.RequirementsUpdated,
            updated.BuildName
        );
    }

    /// <summary>Removes completed phantom requirements from a project without changing unrelated fields.</summary>
    private async Task<ColonizationProject> ClearPhantomCommoditiesAsync(
        ColonizationProject project,
        CancellationToken cancellationToken = default
    )
    {
        Dictionary<string, int> zeroes = ColonizationCommodityMaps.PhantomZeroPatchMap(project.Commodities);
        PreserveJournalRequiredTemplateSlots(project, zeroes);
        if (zeroes.Count == 0)
        {
            return project;
        }

        var cleared = new Dictionary<string, int>(project.Commodities, StringComparer.OrdinalIgnoreCase);
        foreach (string commodity in zeroes.Keys)
        {
            cleared[commodity] = 0;
        }
        ColonizationProject updated = await client.UpdateProjectAsync(
            new ColonizationProjectUpdate { BuildId = project.BuildId, Commodities = zeroes },
            apiKey,
            cancellationToken
        );
        // Prefer the cleared need map when the API echoes a partial merge response.
        if (zeroes.Keys.Any(commodity => updated.Commodities.GetValueOrDefault(commodity) < 0))
        {
            return updated with
            {
                Commodities = cleared,
                RemainingRequired = cleared.Values.Sum(value => Math.Max(0, value)),
            };
        }

        return updated;
    }

    private static Dictionary<string, int> ToRemainingCommodities(ColonizationConstructionDepotSnapshot depot)
    {
        return depot.Resources.ToDictionary(
            resource => resource.Name,
            resource => resource.RemainingAmount,
            StringComparer.OrdinalIgnoreCase
        );
    }

    private static Dictionary<string, int> ApplyContributionToRemaining(
        IReadOnlyDictionary<string, int> commodities,
        IReadOnlyDictionary<string, int> contributions
    )
    {
        var remaining = new Dictionary<string, int>(commodities, StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, int> contribution in contributions)
        {
            string name = ColonizationConstructionState.NormalizeCommodityName(contribution.Key);
            if (name.Length == 0 || contribution.Value <= 0)
            {
                continue;
            }

            int current = remaining.GetValueOrDefault(name);
            int next = Math.Max(0, current - contribution.Value);
            remaining[name] = next;
        }

        return remaining;
    }

    /// <summary>Resolves a project by system and market with cancellation-aware cache recovery.</summary>
    private async Task<ColonizationProjectLookup> FindOrLoadProjectAsync(
        long? systemAddress,
        long marketId,
        CancellationToken cancellationToken = default
    )
    {
        ColonizationProject? project =
            projects.FirstOrDefault(candidate => candidate.MarketId == marketId)
            ?? (localUntrackedProject?.MarketId == marketId ? localUntrackedProject : null);
        if (project is not null || systemAddress is not > 0)
        {
            return new ColonizationProjectLookup(project, LinkedCommander: false);
        }

        int version = profileVersion;
        if (TryGetCachedProject(systemAddress.Value, marketId, out ColonizationProject? cached))
        {
            project = cached;
        }
        else
        {
            project = await client.GetProjectAsync(systemAddress.Value, marketId, cancellationToken);
            if (version != profileVersion)
            {
                return new ColonizationProjectLookup(null, LinkedCommander: false);
            }
            if (project is not null)
            {
                RememberProjectLocation(systemAddress.Value, marketId, project);
            }
        }

        if (project is null)
        {
            return new ColonizationProjectLookup(null, LinkedCommander: false);
        }

        project = await ClearPhantomCommoditiesAsync(project, cancellationToken: cancellationToken);
        if (version != profileVersion)
        {
            return new ColonizationProjectLookup(null, LinkedCommander: false);
        }

        bool linkedCommander = false;
        if (ShouldAutoLinkDockedProject(project))
        {
            await client.LinkCommanderAsync(project.BuildId, commanderName!, apiKey, cancellationToken);
            if (version != profileVersion)
            {
                return new ColonizationProjectLookup(null, LinkedCommander: false);
            }
            localUntrackedProject = null;
            linkedCommander = true;
            InvalidateProjectLocationCache();
        }
        else
        {
            localUntrackedProject = project;
        }

        UpsertProject(project);
        return new ColonizationProjectLookup(project, linkedCommander);
    }

    private bool ShouldAutoLinkDockedProject(ColonizationProject project)
    {
        return !string.IsNullOrWhiteSpace(commanderName)
            && !string.IsNullOrWhiteSpace(project.ArchitectName)
            && string.Equals(commanderName.Trim(), project.ArchitectName.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private bool TryGetCachedProject(long systemAddress, long marketId, out ColonizationProject? project)
    {
        project = null;
        if (projectLocationCache is not { } cache || cache.SystemAddress != systemAddress || cache.MarketId != marketId)
        {
            return false;
        }

        long ageMilliseconds = Environment.TickCount64 - cache.MonotonicTicks;
        if (ageMilliseconds < 0 || ageMilliseconds > ProjectLocationCacheTtl.TotalMilliseconds)
        {
            projectLocationCache = null;
            return false;
        }

        project = cache.Project;
        return true;
    }

    private void RememberProjectLocation(long systemAddress, long marketId, ColonizationProject project)
    {
        projectLocationCache = (systemAddress, marketId, project, Environment.TickCount64);
    }

    private void InvalidateProjectLocationCache()
    {
        projectLocationCache = null;
    }

    private readonly record struct ColonizationProjectLookup(ColonizationProject? Project, bool LinkedCommander);

    private static bool IsLegacyTellus(string? buildType)
    {
        return string.Equals(
            ColonizationBuildCatalog.NormalizeSiteBuildTypeKey(buildType),
            LegacyTellusBuildType,
            StringComparison.OrdinalIgnoreCase
        );
    }

    private bool NeedsLegacyTellusServerMigration(ColonizationProject project)
    {
        return IsLegacyTellus(project.BuildType)
            || (
                !string.IsNullOrWhiteSpace(project.BuildId)
                && (
                    pendingLegacyTellusServerMigrations.Contains(project.BuildId)
                    || FindPendingBuildTypeMigration(RecoveryOwner, project.BuildId) is not null
                )
            );
    }

    private static string CreateDepotPatchSignature(
        string buildId,
        int? maximumRequired,
        Dictionary<string, int> remaining,
        ColonizationConstructionDepotSnapshot? depot,
        string? migratedBuildType
    )
    {
        string signature = ColonizationCommodityMaps.CreateDepotUpdateSignature(
            buildId,
            maximumRequired,
            remaining,
            includeDepot: depot is not null,
            depotFailed: depot?.IsFailed == true
        );
        return migratedBuildType is null ? signature : $"{signature}|type={migratedBuildType}";
    }

    private ColonizationProject ApplyLegacyTellusMigrationResponse(
        string owner,
        string buildId,
        ColonizationProject updated,
        string? migratedBuildType
    )
    {
        if (!IsLegacyTellus(updated.BuildType))
        {
            ClearPendingLegacyTellusServerMigration(owner, buildId);
            return updated;
        }

        return migratedBuildType is not null ? updated with { BuildType = migratedBuildType } : updated;
    }

    private ColonizationProject PreserveRememberedLegacyTellusBuildType(ColonizationProject project)
    {
        bool hasBuildId = !string.IsNullOrWhiteSpace(project.BuildId);
        if (!IsLegacyTellus(project.BuildType))
        {
            // Retain confirmed and pending state across local reinstalls of the same canonical type.
            // Only a different canonical type invalidates a prior legacy classification.
            if (
                hasBuildId
                && TryGetConfirmedLegacyTellusBuildType(project.BuildId, out string? confirmed)
                && !string.Equals(project.BuildType, confirmed, StringComparison.OrdinalIgnoreCase)
            )
            {
                ClearPendingLegacyTellusServerMigration(RecoveryOwner, project.BuildId);
                confirmedLegacyTellusBuildTypes.Remove(project.BuildId);
                depotConfirmedLegacyTellusBuildIds.Remove(project.BuildId);
            }
            return project;
        }

        if (hasBuildId)
        {
            pendingLegacyTellusServerMigrations.Add(project.BuildId);
        }

        if (
            hasBuildId
            && IsDepotConfirmedLegacyTellus(RecoveryOwner, project.BuildId)
            && TryGetConfirmedLegacyTellusBuildType(project.BuildId, out string depotConfirmed)
        )
        {
            return project with { BuildType = depotConfirmed };
        }

        if (LegacyBuildCatalog.TryClassifyLegacyTellusCommodities(project.Commodities, out string classified))
        {
            if (hasBuildId)
            {
                RecordConfirmedLegacyTellusBuildType(project.BuildId, classified, fromDepot: false);
            }
            return project;
        }

        if (hasBuildId && TryGetConfirmedLegacyTellusBuildType(project.BuildId, out string? remembered))
        {
            return project with { BuildType = remembered };
        }

        return project;
    }

    private string? ResolveLegacyTellusServerMigrationBuildType(
        ColonizationProject project,
        ColonizationConstructionDepotSnapshot? depot
    )
    {
        if (!NeedsLegacyTellusServerMigration(project))
        {
            return null;
        }

        bool hasBuildId = !string.IsNullOrWhiteSpace(project.BuildId);
        string? fromDepot = TryClassifyLegacyTellusFromDepot(depot);
        string? resolved = fromDepot;
        if (
            resolved is null
            && hasBuildId
            && IsDepotConfirmedLegacyTellus(RecoveryOwner, project.BuildId)
            && TryGetConfirmedLegacyTellusBuildType(project.BuildId, out string depotRemembered)
        )
        {
            resolved = depotRemembered;
        }

        if (
            resolved is null
            && LegacyBuildCatalog.TryClassifyLegacyTellusCommodities(project.Commodities, out string fromProject)
        )
        {
            resolved = fromProject;
        }

        if (
            resolved is null
            && hasBuildId
            && TryGetConfirmedLegacyTellusBuildType(project.BuildId, out string? remembered)
        )
        {
            resolved = remembered;
        }

        if (resolved is not null && hasBuildId)
        {
            RecordConfirmedLegacyTellusBuildType(project.BuildId, resolved, fromDepot: fromDepot is not null);
        }

        return resolved;
    }

    private void RecordConfirmedLegacyTellusBuildType(string buildId, string buildType, bool fromDepot)
    {
        confirmedLegacyTellusBuildTypes[buildId] = buildType;
        if (fromDepot)
        {
            depotConfirmedLegacyTellusBuildIds.Add(buildId);
        }

        string owner = RecoveryOwner;
        if (
            FindPendingBuildTypeMigration(owner, buildId) is { } pending
            && (
                !string.Equals(pending.BuildType, buildType, StringComparison.OrdinalIgnoreCase)
                || (fromDepot && !pending.ConfirmedByDepot)
            )
        )
        {
            RetainPendingBuildTypeMigration(owner, buildId, buildType);
        }
    }

    private bool IsDepotConfirmedLegacyTellus(string owner, string buildId)
    {
        return depotConfirmedLegacyTellusBuildIds.Contains(buildId)
            || FindPendingBuildTypeMigration(owner, buildId) is { ConfirmedByDepot: true };
    }

    private bool CanContinuePendingBuildTypeMigration(int version) => isEnabled && version == profileVersion;

    private bool TryGetConfirmedLegacyTellusBuildType(string buildId, out string buildType)
    {
        if (confirmedLegacyTellusBuildTypes.TryGetValue(buildId, out string? remembered))
        {
            buildType = remembered;
            return true;
        }

        if (FindPendingBuildTypeMigration(RecoveryOwner, buildId) is { } pending)
        {
            buildType = pending.BuildType;
            return true;
        }

        buildType = string.Empty;
        return false;
    }

    private ColonizationPendingBuildTypeMigration? FindPendingBuildTypeMigration(string owner, string buildId)
    {
        return pendingBuildTypeMigrations.FirstOrDefault(item =>
            string.Equals(item.Owner, owner, StringComparison.Ordinal)
            && string.Equals(item.BuildId, buildId, StringComparison.OrdinalIgnoreCase)
        );
    }

    private void RetainPendingBuildTypeMigration(string owner, string buildId, string buildType)
    {
        if (string.IsNullOrWhiteSpace(buildId) || string.IsNullOrWhiteSpace(buildType))
        {
            return;
        }

        pendingLegacyTellusServerMigrations.Add(buildId);
        confirmedLegacyTellusBuildTypes[buildId] = buildType;
        int index = pendingBuildTypeMigrations.FindIndex(item =>
            string.Equals(item.Owner, owner, StringComparison.Ordinal)
            && string.Equals(item.BuildId, buildId, StringComparison.OrdinalIgnoreCase)
        );
        bool confirmedByDepot = IsDepotConfirmedLegacyTellus(owner, buildId);
        var entry = new ColonizationPendingBuildTypeMigration(owner, buildId, buildType, confirmedByDepot);
        if (index >= 0)
        {
            if (
                string.Equals(
                    pendingBuildTypeMigrations[index].BuildType,
                    buildType,
                    StringComparison.OrdinalIgnoreCase
                )
                && pendingBuildTypeMigrations[index].ConfirmedByDepot == confirmedByDepot
                && !pendingBuildTypeMigrationsDirty
            )
            {
                return;
            }
            pendingBuildTypeMigrations[index] = entry;
        }
        else
        {
            pendingBuildTypeMigrations.Add(entry);
        }

        SavePendingBuildTypeMigrations();
    }

    private void ClearPendingLegacyTellusServerMigration(string owner, string buildId)
    {
        pendingLegacyTellusServerMigrations.Remove(buildId);
        int removed = pendingBuildTypeMigrations.RemoveAll(item =>
            string.Equals(item.Owner, owner, StringComparison.Ordinal)
            && string.Equals(item.BuildId, buildId, StringComparison.OrdinalIgnoreCase)
        );
        if (removed > 0 || pendingBuildTypeMigrationsDirty)
        {
            SavePendingBuildTypeMigrations();
        }
    }

    private void SavePendingBuildTypeMigrations()
    {
        try
        {
            store.SavePendingBuildTypeMigrations(pendingBuildTypeMigrations);
            pendingBuildTypeMigrationsDirty = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            pendingBuildTypeMigrationsDirty = true;
            observer.StatusChanged(
                new(
                    ColonizationDeliveryNoticeKind.LiveEventSkipped,
                    Name: "BuildTypeMigration",
                    Detail: exception.Message
                )
            );
        }
    }

    private static bool IsBestEffortMigrationFailure(Exception exception, CancellationToken cancellationToken)
    {
        return exception is HttpRequestException or InvalidDataException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested);
    }

    private static string ResolveCompletedLegacyTellusBuildType(ColonizationProject project, string? confirmedBuildType)
    {
        if (confirmedBuildType is not null)
        {
            return confirmedBuildType;
        }

        if (
            IsLegacyTellus(project.BuildType)
            && LegacyBuildCatalog.TryResolveSiteBuildType(
                project.BuildType,
                project.Commodities,
                project.MaximumRequired,
                out _,
                out string resolved
            )
        )
        {
            return resolved;
        }

        return project.BuildType;
    }

    private async Task TryMigrateLegacyTellusBuildTypeBeforeCompletionAsync(
        ColonizationProject project,
        string confirmedBuildType,
        CancellationToken cancellationToken
    )
    {
        string owner = RecoveryOwner;
        int version = profileVersion;
        try
        {
            ColonizationProject updated = await client.UpdateProjectAsync(
                new ColonizationProjectUpdate { BuildId = project.BuildId, BuildType = confirmedBuildType },
                apiKey,
                cancellationToken
            );
            if (version != profileVersion)
            {
                return;
            }
            if (!IsLegacyTellus(updated.BuildType))
            {
                ClearPendingLegacyTellusServerMigration(owner, project.BuildId);
            }
            else
            {
                RetainPendingBuildTypeMigration(owner, project.BuildId, confirmedBuildType);
            }
        }
        catch (Exception exception) when (IsBestEffortMigrationFailure(exception, cancellationToken))
        {
            if (version == profileVersion)
            {
                RetainPendingBuildTypeMigration(owner, project.BuildId, confirmedBuildType);
            }
        }
    }

    private async Task RetryPendingBuildTypeMigrationsAsync(
        string owner,
        int version,
        CancellationToken cancellationToken
    )
    {
        if (pendingBuildTypeMigrationsDirty)
        {
            SavePendingBuildTypeMigrations();
        }

        string[] buildIds = pendingBuildTypeMigrations
            .Where(item => string.Equals(item.Owner, owner, StringComparison.Ordinal))
            .Select(item => item.BuildId)
            .ToArray();
        foreach (string buildId in buildIds)
        {
            if (!CanContinuePendingBuildTypeMigration(version))
            {
                return;
            }

            if (FindPendingBuildTypeMigration(owner, buildId) is null)
            {
                continue;
            }

            await RetrySinglePendingBuildTypeMigrationAsync(owner, version, buildId, cancellationToken);
            if (!CanContinuePendingBuildTypeMigration(version))
            {
                return;
            }
        }
    }

    private async Task RetrySinglePendingBuildTypeMigrationAsync(
        string owner,
        int version,
        string buildId,
        CancellationToken cancellationToken
    )
    {
        try
        {
            ColonizationProject? serverProject = await client.GetProjectAsync(buildId, cancellationToken);
            if (!CanContinuePendingBuildTypeMigration(version))
            {
                return;
            }

            ColonizationPendingBuildTypeMigration? current = FindPendingBuildTypeMigration(owner, buildId);
            if (current is null)
            {
                return;
            }

            if (serverProject is null)
            {
                ClearPendingLegacyTellusServerMigration(owner, buildId);
                return;
            }

            if (!IsLegacyTellus(serverProject.BuildType))
            {
                AcknowledgeServerBuildTypes([serverProject]);
                UpdateRetriedBuildTypeInWorkspace(serverProject);
                return;
            }

            string targetBuildType = ResolveRetryTargetLegacyTellusBuildType(owner, buildId, serverProject, current);
            ColonizationProject updated = await client.UpdateProjectAsync(
                new ColonizationProjectUpdate { BuildId = buildId, BuildType = targetBuildType },
                apiKey,
                cancellationToken
            );
            if (version != profileVersion)
            {
                return;
            }

            if (!IsLegacyTellus(updated.BuildType))
            {
                ClearPendingLegacyTellusServerMigration(owner, buildId);
                UpdateRetriedBuildTypeInWorkspace(updated);
            }
        }
        catch (Exception exception) when (IsBestEffortMigrationFailure(exception, cancellationToken))
        {
            // Keep the pending build-type migration retained for a later retry pass.
        }
    }

    private string ResolveRetryTargetLegacyTellusBuildType(
        string owner,
        string buildId,
        ColonizationProject serverProject,
        ColonizationPendingBuildTypeMigration current
    )
    {
        if (
            !IsDepotConfirmedLegacyTellus(owner, buildId)
            && LegacyBuildCatalog.TryClassifyLegacyTellusCommodities(serverProject.Commodities, out string classified)
        )
        {
            RetainPendingBuildTypeMigration(owner, buildId, classified);
            return classified;
        }

        if (
            confirmedLegacyTellusBuildTypes.TryGetValue(buildId, out string? confirmed)
            && !string.Equals(confirmed, current.BuildType, StringComparison.OrdinalIgnoreCase)
        )
        {
            RetainPendingBuildTypeMigration(owner, buildId, confirmed);
            return confirmed;
        }

        return current.BuildType;
    }

    private void UpdateRetriedBuildTypeInWorkspace(ColonizationProject updated)
    {
        ColonizationProject? existing = projects.FirstOrDefault(candidate =>
            string.Equals(candidate.BuildId, updated.BuildId, StringComparison.OrdinalIgnoreCase)
        );
        if (
            existing is not null
            && !string.Equals(existing.BuildType, updated.BuildType, StringComparison.OrdinalIgnoreCase)
        )
        {
            UpsertProject(existing with { BuildType = updated.BuildType });
        }
    }

    private static string? TryClassifyLegacyTellusFromDepot(ColonizationConstructionDepotSnapshot? depot)
    {
        if (depot is null || depot.Resources.Count == 0)
        {
            return null;
        }

        var required = depot
            .Resources.GroupBy(resource => resource.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => (int)Math.Min(int.MaxValue, group.Sum(resource => (long)resource.RequiredAmount)),
                StringComparer.OrdinalIgnoreCase
            );
        return LegacyBuildCatalog.TryClassifyLegacyTellusCommodities(required, out string canonical) ? canonical : null;
    }

    private void UpsertProject(ColonizationProject project)
    {
        if (IsLegacyTellus(project.BuildType))
        {
            project = PreserveRememberedLegacyTellusBuildType(project);
        }
        if (localUntrackedProject?.BuildId == project.BuildId)
        {
            localUntrackedProject = project;
        }

        projects = Sort(
            projects
                .Where(candidate =>
                    !string.Equals(candidate.BuildId, project.BuildId, StringComparison.OrdinalIgnoreCase)
                )
                .Append(project)
        );
        observer.ProjectsChanged();
    }

    private static Dictionary<string, int> ReadJournalContributions(JsonElement root)
    {
        if (!root.TryGetProperty("Contributions", out JsonElement rows) || rows.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement row in rows.EnumerateArray())
        {
            string name = ColonizationConstructionState.NormalizeCommodityName(GetJournalString(row, "Name"));
            int? amount = GetJournalInt32(row, "Amount");
            if (name.Length > 0 && amount is > 0)
            {
                int existing = result.GetValueOrDefault(name);
                if (existing > int.MaxValue - amount.Value)
                {
                    return [];
                }

                result[name] = existing + amount.Value;
            }
        }

        return result;
    }

    private static bool DictionariesEqual(Dictionary<string, int> left, Dictionary<string, int> right)
    {
        return left.Count == right.Count
            && left.All(pair => right.TryGetValue(pair.Key, out int value) && value == pair.Value);
    }
}
