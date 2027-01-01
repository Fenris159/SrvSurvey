using System.Net;
using SrvSurvey.Core.Colonization;

namespace SrvSurvey.Desktop.ViewModels;

public sealed partial class ColonizationViewModel
{
    internal (int Profile, int Lifetime, long Dock) LinkVersion =>
        (recovery.ProfileVersion, projectCarrierLifetime, DockedCarrierMarketId);

    private const string LinkAccessChanged = "Project access changed. Reopen the project to check permissions.";

    private static string LinkFailure(Exception error) =>
        error is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
            ? $"Raven denied access. Check your API key and project permissions. {error.Message}"
            : error.Message;

    private async Task<bool> LinkSignerMatchesAsync(string key)
    {
        string? signer = await client.GetCommanderByApiKeyAsync(key, CancellationToken.None);
        return !string.IsNullOrWhiteSpace(signer)
            && string.Equals(signer.Trim(), CommanderName, StringComparison.OrdinalIgnoreCase);
    }

    internal bool CanEditLinks(ColonizationProject project) =>
        !disposed
        && IsEnabled
        && hasCurrentShoppingProjects
        && projectScope.IsAffiliated(project)
        && ColonizationProjectCarrierLinks.CanLink(project)
        && (
            ColonizationSiteVisibility.CommanderIsArchitect(project.ArchitectName, CommanderName)
            || project.HasCommander(CommanderName)
        );

    internal bool CanRemoveCommander(ColonizationProject project, string name) =>
        !ColonizationSiteVisibility.CommanderIsArchitect(project.ArchitectName, name)
        || ColonizationSiteVisibility.CommanderIsArchitect(project.ArchitectName, CommanderName);

    internal async Task<ColonizationCarrierChoice[]> SearchLinkCarriersAsync(ProjectLinksEditor editor, string name)
    {
        if (
            editor.Version != LinkVersion
            || !CanEditLinks(editor.Project)
            || client is not IRavenColonialNexusWriter search
            || CommanderName is null
            || recovery.ApiKey is not { } key
        )
        {
            throw new InvalidDataException("Check the active commander and Raven key before searching.");
        }
        IReadOnlyList<ColonizationNexusCarrierMatch> results = await search.FindNexusCarriersAsync(
            name,
            CommanderName,
            key,
            CancellationToken.None
        );
        ColonizationCarrierChoice[] known = LinkOptions();
        return results
            .Select(match =>
            {
                ColonizationCarrierChoice? existing = known.FirstOrDefault(item => item.MarketId == match.MarketId);
                return existing is not null && IsCallsign(existing.Callsign)
                    ? existing
                    : new ColonizationCarrierChoice(match.MarketId, match.Label)
                    {
                        Callsign = match.Name.Trim().ToUpperInvariant(),
                        LastRefresh = existing?.LastRefresh,
                    };
            })
            .ToArray();
    }

    internal async Task<bool> SaveProjectLinksAsync(ProjectLinksEditor editor)
    {
        ColonizationProject original = editor.Project;
        if (
            IsBusy
            || editor.Version != LinkVersion
            || !CanEditLinks(original)
            || recovery.ApiKey is not { } key
            || editor.Carriers && client is not IRavenColonialProjectCarrierClient
        )
        {
            editor.Status = "Check project access, docking and the active commander. Reopen the project when ready.";
            return false;
        }
        if (
            editor.Carriers
            && (
                editor.CarrierIds.Distinct().Count() != editor.Rows.Count
                || editor
                    .Rows.Where(row => row.HasDuplicates)
                    .GroupBy(row => row.Selected.Callsign)
                    .Any(group => group.Count() > 1)
            )
        )
        {
            editor.Status = "Keep one MarketID per callsign. Remove the extra row before saving.";
            return false;
        }
        IsBusy = true;
        PauseCurrentSystemPlanning();
        var verified = new List<string>();
        try
        {
            if (!await LinkSignerMatchesAsync(key) || editor.Version != LinkVersion)
            {
                editor.Status = "The Raven key does not match the active commander.";
                return false;
            }
            await UpdateProjectLinksAsync(editor, verified);
            if (editor.Carriers)
            {
                SaveReviewedLinks(editor);
            }
            StatusMessage = $"Links verified for {original.BuildName}.";
            return true;
        }
        catch (Exception error)
            when (error
                    is HttpRequestException
                        or InvalidDataException
                        or TaskCanceledException
                        or IOException
                        or UnauthorizedAccessException
            )
        {
            editor.Status = $"{LinkFailure(error)} Refresh projects before retrying.";
            if (verified.Count > 0)
            {
                editor.Status += $"\nVerified changes: {string.Join("   ", verified)}";
            }
            return false;
        }
        finally
        {
            IsBusy = false;
            await RefreshPendingAsync(CancellationToken.None);
        }
    }

    private void SaveReviewedLinks(ProjectLinksEditor editor)
    {
        string prefix = editor.Project.BuildId + "/";
        reviewedCarrierLinks.RemoveWhere(key => key.StartsWith(prefix, StringComparison.Ordinal));
        foreach (CarrierLinkRow row in editor.Rows.Where(row => row.HasDuplicates))
        {
            reviewedCarrierLinks.UnionWith(ReviewKeys(editor.Project.BuildId, row.Selected, row.Options));
        }
        settingsStore.SaveReviewedCarrierLinks(CommanderName!, reviewedCarrierLinks);
        UpdateCarrierLinkWarning();
    }

    private async Task<ColonizationProject> RefreshProjectLinksAsync(ProjectLinksEditor editor, bool removedSelf)
    {
        ColonizationProject project = editor.Project;
        string buildId = project.BuildId;
        ColonizationProject? fresh = await client.GetProjectAsync(buildId, CancellationToken.None);
        if (
            editor.Version != LinkVersion
            || fresh?.BuildId != buildId
            || fresh.BuildName != project.BuildName
            || fresh.SystemAddress != project.SystemAddress
            || !string.Equals(
                fresh.ArchitectName?.Trim(),
                project.ArchitectName?.Trim(),
                StringComparison.OrdinalIgnoreCase
            )
            || !ColonizationProjectCarrierLinks.CanLink(fresh)
            || fresh.LinkedFleetCarriers is null
            || fresh.Commanders is null
        )
        {
            throw new InvalidDataException("The project or commander changed.");
        }
        ApplyProjectCarrierLinks(
            buildId,
            current =>
                current with
                {
                    LinkedFleetCarriers = fresh.LinkedFleetCarriers,
                    Commanders = fresh.Commanders,
                    IsProtected = fresh.IsProtected,
                }
        );
        if (!removedSelf && !CanEditLinks(fresh))
        {
            throw new InvalidDataException(LinkAccessChanged);
        }
        return fresh;
    }

    private bool LinksMatch(
        ProjectLinksEditor editor,
        ColonizationProject fresh,
        HashSet<long> expectedCarriers,
        long[] removeCarriers,
        HashSet<string> expectedCommanders,
        string[] removeCommanders
    )
    {
        return editor.Carriers
            ? expectedCarriers.SetEquals(fresh.LinkedFleetCarriers.Select(link => link.MarketId))
                && fresh.LinkedFleetCarriers.All(link =>
                    !removeCarriers.Contains(link.MarketId) || link.AssignedCommodities is { Count: 0 }
                )
                && editor.Rows.All(row =>
                    fresh.LinkedFleetCarriers.All(link =>
                        link.MarketId != row.Selected.MarketId
                        || string.Equals(link.Name?.Trim(), row.Selected.Callsign, StringComparison.OrdinalIgnoreCase)
                        || editor.Project.LinkedFleetCarriers.Any(original =>
                            original.MarketId == link.MarketId
                            && (
                                string.IsNullOrWhiteSpace(link.Name)
                                || string.Equals(
                                    original.Name?.Trim(),
                                    link.Name.Trim(),
                                    StringComparison.OrdinalIgnoreCase
                                )
                            )
                        )
                    )
                )
            : expectedCommanders.SetEquals(fresh.Commanders.Keys)
                && fresh.Commanders.All(pair =>
                    !removeCommanders.Contains(pair.Key, StringComparer.OrdinalIgnoreCase)
                    || pair.Value is { Count: 0 } && CanRemoveCommander(fresh, pair.Key)
                );
    }

    private async Task UpdateProjectLinksAsync(ProjectLinksEditor editor, List<string> verified)
    {
        ColonizationProject project = editor.Project;
        string buildId = project.BuildId;
        var expectedCarriers = project.LinkedFleetCarriers.Select(link => link.MarketId).ToHashSet();
        var expectedCommanders = project.Commanders.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        long[] removeCarriers = expectedCarriers.Where(id => id > 0).Except(editor.CarrierIds).ToArray();
        bool IsSelf(string name) => string.Equals(name.Trim(), CommanderName, StringComparison.OrdinalIgnoreCase);
        string[] removeCommanders = expectedCommanders
            .Except(editor.Commanders, StringComparer.OrdinalIgnoreCase)
            .OrderBy(IsSelf)
            .ToArray();

        async Task VerifyAsync(bool removedSelf = false)
        {
            ColonizationProject fresh = await RefreshProjectLinksAsync(editor, removedSelf);
            if (!LinksMatch(editor, fresh, expectedCarriers, removeCarriers, expectedCommanders, removeCommanders))
            {
                throw new InvalidDataException(
                    "Check for changed links, commodity assignments or removal of the architect."
                );
            }
        }

        await VerifyAsync();
        if (editor.Carriers)
        {
            var writer = (IRavenColonialProjectCarrierClient)client;
            foreach (long id in editor.CarrierIds.Except(expectedCarriers).ToArray())
            {
                await writer.LinkProjectCarrierAsync(buildId, id, CancellationToken.None);
                expectedCarriers.Add(id);
                await VerifyAsync();
                verified.Add($"+ {id}");
            }
            foreach (long id in removeCarriers)
            {
                await writer.UnlinkProjectCarrierAsync(buildId, id, CancellationToken.None);
                expectedCarriers.Remove(id);
                await VerifyAsync();
                verified.Add($"− {id}");
            }
        }
        else
        {
            foreach (
                string name in editor.Commanders.Except(expectedCommanders, StringComparer.OrdinalIgnoreCase).ToArray()
            )
            {
                await client.LinkCommanderAsync(buildId, name, CancellationToken.None);
                expectedCommanders.Add(name);
                await VerifyAsync();
                verified.Add($"+ {name}");
            }
            foreach (string name in removeCommanders)
            {
                await client.UnlinkCommanderAsync(buildId, name, CancellationToken.None);
                expectedCommanders.Remove(name);
                await VerifyAsync(removedSelf: IsSelf(name));
                verified.Add($"− {name}");
            }
        }
    }
}
