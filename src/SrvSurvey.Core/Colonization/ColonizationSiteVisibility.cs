using System.Net;

namespace SrvSurvey.Core.Colonization;

public static class ColonizationSiteVisibility
{
    public static bool CommanderIsArchitect(string? systemArchitect, string? commanderName)
    {
        return !string.IsNullOrWhiteSpace(systemArchitect)
            && !string.IsNullOrWhiteSpace(commanderName)
            && string.Equals(systemArchitect.Trim(), commanderName.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool CanLoadSystem(string? systemArchitect, string? commanderName)
    {
        return string.IsNullOrWhiteSpace(systemArchitect) || CommanderIsArchitect(systemArchitect, commanderName);
    }

    public static bool CanViewerSeeSite(ColonizationSystemSite site, bool isArchitect, ColonizationBuildCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(catalog);
        return site.Status != ColonizationSystemSiteStatus.Plan
            || isArchitect
            || (
                catalog.IsOrbitalSiteBuildType(site.BuildType) && catalog.TryResolveSiteBuildType(site.BuildType, out _)
            );
    }

    public static async Task<bool> IsCommanderNexusMemberAsync(
        IRavenColonialClient client,
        long systemAddress,
        string? commanderName,
        string? apiKey,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(client);
        if (
            systemAddress <= 0
            || client is not IRavenColonialNexusReader reader
            || string.IsNullOrWhiteSpace(commanderName)
            || string.IsNullOrWhiteSpace(apiKey)
        )
        {
            return false;
        }

        string commander = commanderName.Trim();
        try
        {
            foreach (
                ColonizationNexusSummary entry in await reader
                    .GetCommanderNexusesAsync(commander, apiKey, cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                cancellationToken.ThrowIfCancellationRequested();
                ColonizationNexus? nexus = await ReadAccessibleNexusAsync(
                        reader,
                        entry.Id,
                        commander,
                        apiKey,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                if (
                    nexus is not null
                    && nexus.Systems.Any(item => item.SystemAddress == systemAddress)
                    && nexus
                        .Commanders.Append(nexus.Owner)
                        .Any(name => string.Equals(name?.Trim(), commander, StringComparison.OrdinalIgnoreCase))
                )
                {
                    return true;
                }
            }
        }
        catch (RavenColonialServiceException exception)
            when (exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return false;
        }
        catch (HttpRequestException exception)
        {
            throw new InvalidDataException("Raven Colonial could not verify Nexus membership. Try again.", exception);
        }

        return false;
    }

    private static async Task<ColonizationNexus?> ReadAccessibleNexusAsync(
        IRavenColonialNexusReader reader,
        string id,
        string commander,
        string key,
        CancellationToken token
    )
    {
        try
        {
            return await reader.GetNexusAsync(id, commander, key, token).ConfigureAwait(false);
        }
        catch (RavenColonialServiceException exception)
            when (exception.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return null;
        }
    }
}
