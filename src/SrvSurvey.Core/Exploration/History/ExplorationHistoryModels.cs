using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Exploration.History;

public enum ExplorationDataStatus
{
    Unsold,
    Sold,
    Lost,
    Paid,
}

[Flags]
public enum ExplorationNotables
{
    None = 0,
    EarthLikeWorld = 1,
    WaterWorld = 2,
    AmmoniaWorld = 4,
    TerraformableWorld = 8,
    GreenGasGiant = 16,
    StellarPhenomena = 32,
    NeutronStar = 64,
    BlackHole = 128,
}

public sealed record ExplorationHistoryQuery(
    ExplorationDataStatus? Status = null,
    string SearchText = "",
    int Offset = 0,
    int PageSize = 50,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ThroughUtc = null,
    ExplorationHistoryAnchor? SelectionAnchor = null
)
{
    /// <summary>Includes payment receipts alongside collected data; the Paid filter also selects receipts explicitly.</summary>
    public bool IncludePayments { get; init; }
}

public sealed record ExplorationHistorySummary
{
    public long UnsoldValue { get; init; }
    public long SoldValue { get; init; }
    public long LostValue { get; init; }
    public long SaleEarnings { get; init; }
    public long? ActualSaleEarnings { get; init; }
    public long? TrackedUnsoldValue { get; init; }
    public bool IsSurveyValueAvailable { get; init; } = true;
    public int UnrecordedPayouts { get; init; }
    public int UnsoldSystems { get; init; }
    public int SoldSystems { get; init; }
    public int LostSystems { get; init; }
    public int SourceFiles { get; init; }
    public bool HasCommanderHistory { get; init; }
    public bool IsComplete { get; init; }
    public bool RecoveryConfirmationRequired { get; init; }
    public string? RecoveryIdentity { get; init; }
    public string? Notice { get; init; }
}

/// <summary>A retained original observation identifies its collection independently of replayed database IDs and dates.</summary>
public sealed record ExplorationHistoryAnchor(string SourceName, long Offset, string Hash);

public sealed record ExplorationHistoryRow
{
    public long Id { get; init; }
    public ExplorationHistoryAnchor? Anchor { get; init; }
    public string SystemName { get; init; } = string.Empty;
    public long? SystemAddress { get; init; }
    public double? X { get; init; }
    public double? Y { get; init; }
    public double? Z { get; init; }
    public DateTimeOffset? FirstCollected { get; init; }
    public DateTimeOffset? LastCollected { get; init; }
    public DateTimeOffset? SettledAt { get; init; }
    public ExplorationDataStatus Status { get; init; }
    public long EstimatedValue { get; init; }
    public int ScannedBodies { get; init; }
    public int MappedBodies { get; init; }
    public ExplorationNotables Notables { get; init; }
    public ExplorationPaymentDetails? Payment { get; init; }
}

public sealed record ExplorationPaymentDetails(
    long? ActualEarnings,
    int? JumpCount,
    double? DistanceTravelled,
    int? LandedBodies,
    IReadOnlyList<string> Systems,
    bool HasBodyDetails
);

public sealed record ExplorationHistoryPage(
    IReadOnlyList<ExplorationHistoryRow> Rows,
    int TotalRows,
    int Offset,
    int PageSize,
    ExplorationHistorySummary Summary,
    long? SelectedRowId = null,
    ExplorationHistoryRow? SelectedRow = null
);

public sealed record ExplorationHistoryDetails(
    long RowId,
    IReadOnlyList<JournalEventEnvelope> Events,
    string? Notice = null
);

public sealed record ExplorationHistoryProgress(
    int ProcessedFiles,
    int TotalFiles,
    string CurrentFile,
    bool IsPreparing = false,
    bool IsDiscovering = false
);

public static class ExplorationHistoryDiagnostics
{
    public static string FormatSyncFailure(
        string? frontierId,
        bool isLive,
        bool confirmationRequired,
        Exception exception
    )
    {
        ArgumentNullException.ThrowIfNull(exception);
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"[ExplorationHistory] sync-failed; commander={frontierId ?? "none"}; mode={(isLive ? "live" : "legacy")}; confirmationRequired={confirmationRequired}; error={exception.GetType().Name}: {exception.Message}"
        );
    }

    public static string FormatRecoveryPaused(
        string? frontierId,
        bool isLive,
        string? recoveryIdentity,
        string? notice
    ) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"[ExplorationHistory] recovery-paused; commander={frontierId ?? "none"}; mode={(isLive ? "live" : "legacy")}; recoveryIdentity={recoveryIdentity ?? "none"}; notice={notice ?? "none"}"
        );

    public static string FormatRecoveryResumed(string? frontierId, bool isLive, int sourceFiles, bool isComplete) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"[ExplorationHistory] recovery-resumed; commander={frontierId ?? "none"}; mode={(isLive ? "live" : "legacy")}; sources={sourceFiles}; complete={isComplete}"
        );
}
