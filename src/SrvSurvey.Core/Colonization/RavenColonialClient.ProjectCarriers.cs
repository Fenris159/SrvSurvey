using System.Globalization;

namespace SrvSurvey.Core.Colonization;

/// <summary>Links a Fleet Carrier to an existing Raven build project.</summary>
public interface IRavenColonialProjectCarrierClient
{
    Task LinkProjectCarrierAsync(
        string buildId,
        long marketId,
        string? apiKey,
        CancellationToken cancellationToken = default
    );

    Task UnlinkProjectCarrierAsync(
        string buildId,
        long marketId,
        string? apiKey,
        CancellationToken cancellationToken = default
    );
}

public sealed partial class RavenColonialClient : IRavenColonialProjectCarrierClient
{
    public Task LinkProjectCarrierAsync(
        string buildId,
        long marketId,
        string? apiKey,
        CancellationToken cancellationToken = default
    ) => ChangeProjectCarrierAsync(buildId, marketId, HttpMethod.Put, apiKey, cancellationToken);

    public Task UnlinkProjectCarrierAsync(
        string buildId,
        long marketId,
        string? apiKey,
        CancellationToken cancellationToken = default
    ) => ChangeProjectCarrierAsync(buildId, marketId, HttpMethod.Delete, apiKey, cancellationToken);

    private Task ChangeProjectCarrierAsync(
        string buildId,
        long marketId,
        HttpMethod method,
        string? apiKey,
        CancellationToken cancellationToken
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(buildId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(marketId);
        return SendWithoutResponseAsync(
            method,
            $"api/project/{Uri.EscapeDataString(buildId.Trim())}/fc/{marketId.ToString(CultureInfo.InvariantCulture)}",
            content: null,
            "update a colonisation project's Fleet Carrier link",
            cancellationToken,
            apiKey
        );
    }
}
