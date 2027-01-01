namespace HotelDruid.Shared;

public static class MaintenanceChainKind
{
    public const string Booking = "booking";
    public const string CancelledBooking = "cancelled-booking";
    public const string PosSale = "pos-sale";
}

public static class MaintenanceTrigger
{
    public const string Api = "api";
    public const string Cli = "cli";
    public const string Ui = "ui";
    public const string Mcp = "mcp";
}

public sealed record MaintenanceRunRequest(
    bool DryRun = true,
    int? BatchSize = null,
    string? ResumeToken = null,
    bool IncludeRetention = true,
    bool IncludeIndexAndCacheValidation = true,
    string? Trigger = null);

public sealed record MaintenanceBlockedItemDto(
    string ChainKind,
    string ChainId,
    string Summary,
    string Reason,
    decimal? OpenBalance,
    DateOnly? LastActivityDate);

public sealed record MaintenanceChainSummaryDto(
    string ChainKind,
    string ChainId,
    string Summary,
    DateOnly LastActivityDate,
    int FiscalYear,
    int RelatedRecordCount,
    int LedgerEntryCount);

public sealed record MaintenanceGuestCandidateDto(
    string ClientId,
    string DisplayName,
    string Reason);

public sealed record MaintenanceIndexIssueDto(
    string Kind,
    string Target,
    string? RecordId,
    string Detail,
    bool Fixed);

public sealed record MaintenanceIndexCacheReportDto(
    int CollectionsChecked,
    int MissingIndexEntriesFound,
    int OrphanedIndexEntriesFound,
    int StaleCollectionCachesFound,
    int BookingLedgerIndexIssuesFound,
    int IssuesFixed,
    bool MemoryCachesReloaded,
    List<MaintenanceIndexIssueDto> Issues);

public sealed record MaintenancePreviewDto(
    DateOnly AsOfDate,
    int RetentionYears,
    DateOnly CutoffDate,
    int TotalChainsEvaluated,
    int ExpiredBookingChains,
    int ExpiredCancelledBookingChains,
    int ExpiredPosSaleChains,
    int TotalExpiredChains,
    int TotalExpiredRecords,
    int TotalExpiredLedgerEntries,
    List<int> PurgedFiscalYears,
    int CarryForwardLinesPlanned,
    int GuestsToRemoveCount,
    int GuestsKeptCount,
    int BlockedCount,
    List<MaintenanceBlockedItemDto> BlockedItems,
    List<MaintenanceChainSummaryDto> SampleExpiredChains,
    List<MaintenanceGuestCandidateDto> SampleGuestsToRemove,
    MaintenanceIndexCacheReportDto IndexAndCacheReport)
{
    public MaintenanceIntegrationEventsDto IntegrationEvents { get; init; } = new();
}

public sealed record MaintenanceCheckpointDto(
    string ResumeToken,
    string RunId,
    DateOnly AsOfDate,
    int RetentionYears,
    DateOnly CutoffDate,
    int TotalChainsPlanned,
    int ChainsProcessed,
    int RemainingChains,
    bool Completed,
    DateTime CreatedUtc,
    DateTime UpdatedUtc);

public sealed record MaintenanceRunResultDto(
    string RunId,
    bool DryRun,
    string Trigger,
    string? TriggeredBy,
    DateTime StartedUtc,
    DateTime CompletedUtc,
    long DurationMs,
    DateOnly AsOfDate,
    int RetentionYears,
    DateOnly CutoffDate,
    int BatchSize,
    int ChainsProcessedInBatch,
    int TotalChainsProcessed,
    int RemainingChains,
    bool Completed,
    string? ResumeToken,
    int ExpiredBookingsRemoved,
    int ExpiredCancelledBookingsRemoved,
    int ExpiredPosSalesRemoved,
    int RelatedRecordsRemoved,
    int LedgerEntriesRemoved,
    int CarryForwardEntriesWritten,
    List<int> CarryForwardFiscalYears,
    int GuestsRemoved,
    int GuestsKept,
    int BlockedCount,
    List<MaintenanceBlockedItemDto> BlockedItems,
    MaintenanceIndexCacheReportDto IndexAndCacheReport,
    bool IdempotentNoOp)
{
    /// <summary>Removed in this batch for a live run; planned removals for a dry run.</summary>
    public MaintenanceIntegrationEventsDto IntegrationEvents { get; init; } = new();
}

public sealed record MaintenanceRunHistoryItemDto(
    string RunId,
    bool DryRun,
    string Trigger,
    string? TriggeredBy,
    DateTime StartedUtc,
    DateTime CompletedUtc,
    long DurationMs,
    DateOnly AsOfDate,
    int RetentionYears,
    DateOnly CutoffDate,
    int ChainsProcessed,
    int RemainingChains,
    bool Completed,
    string? ResumeToken,
    int ExpiredBookingsRemoved,
    int ExpiredCancelledBookingsRemoved,
    int ExpiredPosSalesRemoved,
    int RelatedRecordsRemoved,
    int LedgerEntriesRemoved,
    int CarryForwardEntriesWritten,
    int GuestsRemoved,
    int BlockedCount,
    int IndexAndCacheIssuesFound,
    int IndexAndCacheIssuesFixed)
{
    public MaintenanceIntegrationEventsDto IntegrationEvents { get; init; } = new();
}

public sealed record MaintenanceIntegrationEventsDto(
    int ChainEvents = 0,
    int ChainEventDeliveries = 0,
    int ExpiredEvents = 0,
    int ExpiredEventDeliveries = 0,
    int RemainingExpiredEvents = 0)
{
    public int TotalEvents => ChainEvents + ExpiredEvents;
    public int TotalDeliveries => ChainEventDeliveries + ExpiredEventDeliveries;
}
