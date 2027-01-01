using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

/// <summary>
/// Event-based retention cleanup and data maintenance engine.
/// Runs strictly on demand (Admin API, Manager CLI via cron/Task Scheduler, Admin UI, or MCP) with no internal timers.
/// Distinct from GDPR erasure: retention cleanup purges entire expired transaction chains (and only removes guests
/// once no remaining records reference them), writes per-fiscal-year carried-forward ledger opening balances so
/// trial balances and BillingInvariants remain identical, and validates/rebuilds indexes and caches.
/// </summary>
public sealed partial class DataMaintenanceService
{
    public const string RunsCollection = "maintenance_runs";
    public const string CheckpointsCollection = "maintenance_checkpoints";
    public const int DefaultBatchSize = 50;
    public const int MaxBatchSize = 1000;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly string[] EndpointCacheTags =
    [
        "clients", "bookings", "cancelled_bookings", "booking_guests", "booking_costs",
        "stay_groups", "expenses", "pos_sales", "money_history", "ledger",
        "rooms", "reports", "billing_documents", "billing_folios", "billing_charges",
        "billing_open_items", "billing_debtors", "billing_payers", "billing_dunning_documents"
    ];

    private readonly IKeyValueStore _store;
    private readonly ILedgerRepository _ledger;
    private readonly IBookingLedgerIndexRepository _ledgerIndex;
    private readonly ISystemConfigurationStore _configStore;
    private readonly IAccountChart _charts;
    private readonly IBillingClock _clock;
    private readonly string _dataRoot;
    private readonly IListPayloadCache? _listCache;
    private readonly IEndpointQueryCache? _endpointCache;
    private readonly BookingOpenDue? _openDue;
    private readonly SecurePath.SecurePathService? _secure;
    private readonly IEventPublisher? _events;
    private readonly ILogger<DataMaintenanceService> _logger;
    private readonly BillingService? _billing;
    private readonly SemaphoreSlim _runGate = new(1, 1);

    public DataMaintenanceService(
        IKeyValueStore store,
        ILedgerRepository ledger,
        IBookingLedgerIndexRepository ledgerIndex,
        ISystemConfigurationStore configStore,
        IAccountChart charts,
        IBillingClock clock,
        string dataRoot,
        ILogger<DataMaintenanceService> logger,
        IListPayloadCache? listCache = null,
        IEndpointQueryCache? endpointCache = null,
        BookingOpenDue? openDue = null,
        SecurePath.SecurePathService? secure = null,
        BillingService? billing = null,
        IEventPublisher? events = null)
    {
        _store = store;
        _ledger = ledger;
        _ledgerIndex = ledgerIndex;
        _configStore = configStore;
        _charts = charts;
        _clock = clock;
        _dataRoot = dataRoot;
        _logger = logger;
        _listCache = listCache;
        _endpointCache = endpointCache;
        _openDue = openDue;
        _secure = secure;
        _billing = billing;
        _events = events;
    }

    public static int ResolveRetentionYears(SystemConfiguration? config)
    {
        var p = config?.Privacy;
        if (p?.AccountingRetentionYears is int acc && p?.InvoiceRetentionYears is int inv)
            return Math.Max(1, Math.Max(acc, inv));
        if (p?.AccountingRetentionYears is int accOnly)
            return Math.Max(1, accOnly);
        if (p?.InvoiceRetentionYears is int invOnly)
            return Math.Max(1, invOnly);
        return CoreRetentionRuleProvider.DefaultAccountingRetentionYears;
    }

    // ─── Preview ────────────────────────────────────────────────────────────

    public async Task<MaintenancePreviewDto> PreviewAsync(
        bool includeRetention = true,
        bool includeIndexAndCacheValidation = true)
    {
        await _runGate.WaitAsync();
        try
        {
            var config = await _configStore.GetAsync();
            var asOfDate = DateOnly.FromDateTime(_clock.UtcNow);
            var retentionYears = ResolveRetentionYears(config);
            var cutoffDate = asOfDate.AddYears(-retentionYears);

            MaintenancePlan? plan = null;
            if (includeRetention)
                plan = await BuildPlanAsync(asOfDate, retentionYears, cutoffDate);

            var indexReport = includeIndexAndCacheValidation
                ? await ValidateAndRepairIndexesAndCachesAsync(dryRun: true)
                : EmptyIndexReport();

            if (plan is null)
            {
                return new MaintenancePreviewDto(
                    AsOfDate: asOfDate,
                    RetentionYears: retentionYears,
                    CutoffDate: cutoffDate,
                    TotalChainsEvaluated: 0,
                    ExpiredBookingChains: 0,
                    ExpiredCancelledBookingChains: 0,
                    ExpiredPosSaleChains: 0,
                    TotalExpiredChains: 0,
                    TotalExpiredRecords: 0,
                    TotalExpiredLedgerEntries: 0,
                    PurgedFiscalYears: [],
                    CarryForwardLinesPlanned: 0,
                    GuestsToRemoveCount: 0,
                    GuestsKeptCount: 0,
                    BlockedCount: 0,
                    BlockedItems: [],
                    SampleExpiredChains: [],
                    SampleGuestsToRemove: [],
                    IndexAndCacheReport: indexReport);
            }

            var carryForwardPreview = ComputeCarryForwardPlan(plan.ExpiredChains, plan.ExistingCarryForwardEntries);
            var eventPreview = PreviewIntegrationEvents(await BuildIntegrationEventPlanAsync(plan.ExpiredChains, cutoffDate, plan.AllChainReferences));

            return new MaintenancePreviewDto(
                AsOfDate: asOfDate,
                RetentionYears: retentionYears,
                CutoffDate: cutoffDate,
                TotalChainsEvaluated: plan.TotalChainsEvaluated,
                ExpiredBookingChains: plan.ExpiredChains.Count(c => c.Kind == MaintenanceChainKind.Booking),
                ExpiredCancelledBookingChains: plan.ExpiredChains.Count(c => c.Kind == MaintenanceChainKind.CancelledBooking),
                ExpiredPosSaleChains: plan.ExpiredChains.Count(c => c.Kind == MaintenanceChainKind.PosSale),
                TotalExpiredChains: plan.ExpiredChains.Count,
                TotalExpiredRecords: plan.ExpiredChains.Sum(c => c.RelatedRecordCount),
                TotalExpiredLedgerEntries: plan.ExpiredChains.Sum(c => c.LedgerEntries.Count),
                PurgedFiscalYears: carryForwardPreview.Keys.OrderBy(y => y).ToList(),
                CarryForwardLinesPlanned: carryForwardPreview.Values.Sum(v => v.Count),
                GuestsToRemoveCount: plan.GuestsToRemove.Count,
                GuestsKeptCount: plan.GuestsKeptCount,
                BlockedCount: plan.BlockedItems.Count,
                BlockedItems: plan.BlockedItems,
                SampleExpiredChains: plan.ExpiredChains
                    .Take(50)
                    .Select(c => new MaintenanceChainSummaryDto(
                        c.Kind, c.PrimaryId, c.Summary, c.LastActivityDate,
                        c.LastActivityDate.Year, c.RelatedRecordCount, c.LedgerEntries.Count))
                    .ToList(),
                SampleGuestsToRemove: plan.GuestsToRemove.Take(50).ToList(),
                IndexAndCacheReport: indexReport) with { IntegrationEvents = eventPreview };
        }
        finally
        {
            _runGate.Release();
        }
    }

    // ─── Run (batched, resumable, idempotent) ───────────────────────────────

    public async Task<MaintenanceRunResultDto> RunAsync(
        MaintenanceRunRequest request,
        string? triggeredBy = null,
        string defaultTrigger = MaintenanceTrigger.Api)
    {
        await _runGate.WaitAsync();
        try
        {
            var sw = Stopwatch.StartNew();
            var startedUtc = _clock.UtcNow;
            var trigger = string.IsNullOrWhiteSpace(request.Trigger) ? defaultTrigger : request.Trigger.Trim().ToLowerInvariant();
            var batchSize = Math.Clamp(request.BatchSize ?? DefaultBatchSize, 1, MaxBatchSize);
            var config = await _configStore.GetAsync();
            var asOfDate = DateOnly.FromDateTime(startedUtc);
            var retentionYears = ResolveRetentionYears(config);
            var cutoffDate = asOfDate.AddYears(-retentionYears);

            // Open items are derived from allocations; bring stored ones up to date before deciding what is unpaid.
            if (!request.DryRun && _billing is not null)
                await _billing.RepairOpenItemsAsync();

            // Dry run: evaluate preview without mutating anything, record run history
            if (request.DryRun)
            {
                var plan = request.IncludeRetention
                    ? await BuildPlanAsync(asOfDate, retentionYears, cutoffDate)
                    : null;
                var idxReport = request.IncludeIndexAndCacheValidation
                    ? await ValidateAndRepairIndexesAndCachesAsync(dryRun: true)
                    : EmptyIndexReport();

                var runId = $"maint_{startedUtc:yyyyMMddHHmmss}_{Guid.NewGuid():N}"[..32];
                var completedUtc = _clock.UtcNow;
                sw.Stop();

                var cfPreview = plan is not null
                    ? ComputeCarryForwardPlan(plan.ExpiredChains, plan.ExistingCarryForwardEntries)
                    : new Dictionary<int, List<CarryForwardLine>>();

                var result = new MaintenanceRunResultDto(
                    RunId: runId,
                    DryRun: true,
                    Trigger: trigger,
                    TriggeredBy: triggeredBy,
                    StartedUtc: startedUtc,
                    CompletedUtc: completedUtc,
                    DurationMs: sw.ElapsedMilliseconds,
                    AsOfDate: asOfDate,
                    RetentionYears: retentionYears,
                    CutoffDate: cutoffDate,
                    BatchSize: batchSize,
                    ChainsProcessedInBatch: 0,
                    TotalChainsProcessed: 0,
                    RemainingChains: plan?.ExpiredChains.Count ?? 0,
                    Completed: true,
                    ResumeToken: null,
                    ExpiredBookingsRemoved: 0,
                    ExpiredCancelledBookingsRemoved: 0,
                    ExpiredPosSalesRemoved: 0,
                    RelatedRecordsRemoved: 0,
                    LedgerEntriesRemoved: 0,
                    CarryForwardEntriesWritten: 0,
                    CarryForwardFiscalYears: cfPreview.Keys.OrderBy(y => y).ToList(),
                    GuestsRemoved: 0,
                    GuestsKept: plan?.GuestsKeptCount ?? 0,
                    BlockedCount: plan?.BlockedItems.Count ?? 0,
                    BlockedItems: plan?.BlockedItems ?? [],
                    IndexAndCacheReport: idxReport,
                    IdempotentNoOp: true);

                var dryEventPlan = plan is not null ? await BuildIntegrationEventPlanAsync(plan.ExpiredChains, cutoffDate, plan.AllChainReferences) : null;
                var dryResult = result with { IntegrationEvents = PreviewIntegrationEvents(dryEventPlan) };
                await PersistRunHistoryAsync(dryResult);
                return dryResult;
            }

            // Live run: load or create checkpoint
            MaintenanceCheckpointStorage? checkpoint = null;
            if (!string.IsNullOrWhiteSpace(request.ResumeToken))
            {
                checkpoint = await _store.GetAsync<MaintenanceCheckpointStorage>(CheckpointsCollection, request.ResumeToken.Trim());
                if (checkpoint is null)
                    throw new InvalidOperationException($"Maintenance checkpoint '{request.ResumeToken}' not found.");

                if (checkpoint.Completed)
                {
                    sw.Stop();
                    return new MaintenanceRunResultDto(
                        RunId: checkpoint.RunId,
                        DryRun: false,
                        Trigger: trigger,
                        TriggeredBy: triggeredBy,
                        StartedUtc: startedUtc,
                        CompletedUtc: _clock.UtcNow,
                        DurationMs: sw.ElapsedMilliseconds,
                        AsOfDate: checkpoint.AsOfDate,
                        RetentionYears: checkpoint.RetentionYears,
                        CutoffDate: checkpoint.CutoffDate,
                        BatchSize: batchSize,
                        ChainsProcessedInBatch: 0,
                        TotalChainsProcessed: checkpoint.ChainsProcessed,
                        RemainingChains: 0,
                        Completed: true,
                        ResumeToken: null,
                        ExpiredBookingsRemoved: 0,
                        ExpiredCancelledBookingsRemoved: 0,
                        ExpiredPosSalesRemoved: 0,
                        RelatedRecordsRemoved: 0,
                        LedgerEntriesRemoved: 0,
                        CarryForwardEntriesWritten: 0,
                        CarryForwardFiscalYears: [],
                        GuestsRemoved: 0,
                        GuestsKept: 0,
                        BlockedCount: 0,
                        BlockedItems: [],
                        IndexAndCacheReport: EmptyIndexReport(),
                        IdempotentNoOp: true);
                }

                asOfDate = checkpoint.AsOfDate;
                retentionYears = checkpoint.RetentionYears;
                cutoffDate = checkpoint.CutoffDate;
            }

            var livePlan = request.IncludeRetention
                ? await BuildPlanAsync(asOfDate, retentionYears, cutoffDate)
                : null;

            string activeRunId;
            string resumeToken;
            List<string> queue;

            if (checkpoint is null)
            {
                activeRunId = $"maint_{startedUtc:yyyyMMddHHmmss}_{Guid.NewGuid():N}"[..32];
                resumeToken = $"chk_{Guid.NewGuid():N}"[..24];
                queue = livePlan is not null
                    ? livePlan.ExpiredChains.Select(c => c.Key).ToList()
                    : [];
                checkpoint = new MaintenanceCheckpointStorage
                {
                    ResumeToken = resumeToken,
                    RunId = activeRunId,
                    AsOfDate = asOfDate,
                    RetentionYears = retentionYears,
                    CutoffDate = cutoffDate,
                    TotalChainsPlanned = queue.Count,
                    ChainsProcessed = 0,
                    RemainingChainKeys = queue,
                    Completed = false,
                    CreatedUtc = startedUtc,
                    UpdatedUtc = startedUtc
                };
            }
            else
            {
                activeRunId = checkpoint.RunId;
                resumeToken = checkpoint.ResumeToken;
                queue = checkpoint.RemainingChainKeys;
            }

            var queuedKeys = queue.ToHashSet(StringComparer.Ordinal);
            var eventPlan = request.IncludeRetention
                ? await BuildIntegrationEventPlanAsync(
                    livePlan!.ExpiredChains.Where(c => queuedKeys.Contains(c.Key)).ToList(),
                    cutoffDate,
                    livePlan.AllChainReferences)
                : null;
            if (eventPlan is not null && checkpoint.RemainingEventKeys is null)
                checkpoint.RemainingEventKeys = eventPlan.ExpiredKeys.ToList();
            await SaveCheckpointAsync(checkpoint);

            var chainsByKey = livePlan?.ExpiredChains.ToDictionary(c => c.Key, StringComparer.Ordinal)
                ?? new Dictionary<string, ChainPlan>(StringComparer.Ordinal);

            var batchKeys = queue.Take(batchSize).ToList();
            var remainingKeys = queue.Skip(batchKeys.Count).ToList();

            var bookingsRemoved = 0;
            var cancelledRemoved = 0;
            var posRemoved = 0;
            var relatedRemoved = 0;
            var batchChains = new List<ChainPlan>();

            var chainEventsRemoved = 0;
            var chainDeliveriesRemoved = 0;
            var expiredEventsRemoved = 0;
            var expiredDeliveriesRemoved = 0;

            foreach (var key in batchKeys)
            {
                if (!chainsByKey.TryGetValue(key, out var chain))
                    continue; // Already removed in an earlier run (idempotent)

                batchChains.Add(chain);
                // Remove referencing events before the chain so an interrupted run can still find them.
                if (eventPlan is not null && eventPlan.EventsByChain.TryGetValue(chain.Key, out var chainEventIds))
                {
                    foreach (var eventId in chainEventIds)
                    {
                        var removedEvent = await DeleteIntegrationEventAsync(eventId, eventPlan);
                        chainEventsRemoved += removedEvent.Events;
                        chainDeliveriesRemoved += removedEvent.Deliveries;
                    }
                }
                var deleted = await PurgeChainRecordsAsync(chain);
                relatedRemoved += deleted;
                switch (chain.Kind)
                {
                    case MaintenanceChainKind.Booking: bookingsRemoved++; break;
                    case MaintenanceChainKind.CancelledBooking: cancelledRemoved++; break;
                    case MaintenanceChainKind.PosSale: posRemoved++; break;
                }
            }

            // Purge ledger entries for this batch & write/merge carried-forward opening balances
            var (ledgerRemoved, cfWritten, cfYears) = await PurgeLedgerAndWriteCarryForwardAsync(
                batchChains,
                livePlan?.ExistingCarryForwardEntries ?? []);

            var pendingEvents = checkpoint.RemainingEventKeys ?? [];
            if (eventPlan is not null)
            {
                // Standalone events use the same batch size as booking and sale chains.
                var eventBatch = pendingEvents.Take(batchSize).ToList();
                var currentExpired = eventPlan.ExpiredKeys.ToHashSet(StringComparer.Ordinal);
                foreach (var eventKey in eventBatch)
                {
                    if (eventKey.StartsWith("event:", StringComparison.Ordinal))
                    {
                        var eventId = eventKey[6..];
                        // Recheck against current storage: a retained chain still protects its events.
                        // Events belonging to a chain being purged are removed together with that chain.
                        if (currentExpired.Contains(eventKey))
                        {
                            var removedEvent = await DeleteIntegrationEventAsync(eventId, eventPlan);
                            expiredEventsRemoved += removedEvent.Events;
                            expiredDeliveriesRemoved += removedEvent.Deliveries;
                        }
                    }
                    else if (eventKey.StartsWith("delivery:", StringComparison.Ordinal) && currentExpired.Contains(eventKey))
                    {
                        if (await DeleteIfExistsAsync(IntegrationEventService.DeliveriesCollection, eventKey[9..]))
                            expiredDeliveriesRemoved++;
                    }
                }
                pendingEvents = pendingEvents.Skip(eventBatch.Count).ToList();
                checkpoint.RemainingEventKeys = pendingEvents;
            }

            checkpoint.ChainsProcessed += batchKeys.Count;
            checkpoint.RemainingChainKeys = remainingKeys;
            checkpoint.Completed = remainingKeys.Count == 0 && pendingEvents.Count == 0;
            checkpoint.UpdatedUtc = _clock.UtcNow;
            await SaveCheckpointAsync(checkpoint);

            var guestsRemoved = 0;
            var guestsKept = 0;
            var indexReport = EmptyIndexReport();

            if (checkpoint.Completed)
            {
                if (request.IncludeRetention)
                {
                    relatedRemoved += new ComplianceDocumentStore(_dataRoot).PurgeExpired(asOfDate, cutoffDate);
                    (guestsRemoved, guestsKept) = await PurgeUnreferencedGuestsAndPartiesAsync();
                }

                if (request.IncludeIndexAndCacheValidation)
                {
                    indexReport = await ValidateAndRepairIndexesAndCachesAsync(dryRun: false);
                }
                else
                {
                    await ReloadAllMemoryCachesAsync();
                }
            }
            else
            {
                // Keep memory caches consistent between batches
                await ReloadAllMemoryCachesAsync();
            }

            var endUtc = _clock.UtcNow;
            sw.Stop();

            var didAnything = bookingsRemoved > 0
                || cancelledRemoved > 0
                || posRemoved > 0
                || relatedRemoved > 0
                || ledgerRemoved > 0
                || cfWritten > 0
                || guestsRemoved > 0
                || chainEventsRemoved > 0
                || chainDeliveriesRemoved > 0
                || expiredEventsRemoved > 0
                || expiredDeliveriesRemoved > 0
                || indexReport.IssuesFixed > 0;

            var runResult = new MaintenanceRunResultDto(
                RunId: activeRunId,
                DryRun: false,
                Trigger: trigger,
                TriggeredBy: triggeredBy,
                StartedUtc: startedUtc,
                CompletedUtc: endUtc,
                DurationMs: sw.ElapsedMilliseconds,
                AsOfDate: asOfDate,
                RetentionYears: retentionYears,
                CutoffDate: cutoffDate,
                BatchSize: batchSize,
                ChainsProcessedInBatch: batchKeys.Count,
                TotalChainsProcessed: checkpoint.ChainsProcessed,
                RemainingChains: remainingKeys.Count,
                Completed: checkpoint.Completed,
                ResumeToken: checkpoint.Completed ? null : resumeToken,
                ExpiredBookingsRemoved: bookingsRemoved,
                ExpiredCancelledBookingsRemoved: cancelledRemoved,
                ExpiredPosSalesRemoved: posRemoved,
                RelatedRecordsRemoved: relatedRemoved,
                LedgerEntriesRemoved: ledgerRemoved,
                CarryForwardEntriesWritten: cfWritten,
                CarryForwardFiscalYears: cfYears,
                GuestsRemoved: guestsRemoved,
                GuestsKept: guestsKept,
                BlockedCount: livePlan?.BlockedItems.Count ?? 0,
                BlockedItems: livePlan?.BlockedItems ?? [],
                IndexAndCacheReport: indexReport,
                IdempotentNoOp: !didAnything && checkpoint.Completed) with
            {
                IntegrationEvents = new MaintenanceIntegrationEventsDto(
                    ChainEvents: chainEventsRemoved,
                    ChainEventDeliveries: chainDeliveriesRemoved,
                    ExpiredEvents: expiredEventsRemoved,
                    ExpiredEventDeliveries: expiredDeliveriesRemoved,
                    RemainingExpiredEvents: pendingEvents.Count(k => k.StartsWith("event:", StringComparison.Ordinal)))
            };

            await PersistRunHistoryAsync(runResult);
            return runResult;
        }
        finally
        {
            _runGate.Release();
        }
    }

    public async Task<List<MaintenanceRunHistoryItemDto>> ListRunsAsync(int limit = 50)
    {
        var items = await ReadCollectionAsync<MaintenanceRunHistoryItemDto>(RunsCollection);
        return items.Values
            .OrderByDescending(r => r.StartedUtc)
            .Take(Math.Clamp(limit, 1, 500))
            .ToList();
    }

    public async Task<List<MaintenanceCheckpointDto>> ListCheckpointsAsync(bool includeCompleted = false)
    {
        var items = await ReadCollectionAsync<MaintenanceCheckpointStorage>(CheckpointsCollection);
        return items.Values
            .Where(c => includeCompleted || !c.Completed)
            .OrderByDescending(c => c.UpdatedUtc)
            .Select(c => new MaintenanceCheckpointDto(
                c.ResumeToken, c.RunId, c.AsOfDate, c.RetentionYears, c.CutoffDate,
                c.TotalChainsPlanned, c.ChainsProcessed, c.RemainingChainKeys.Count,
                c.Completed, c.CreatedUtc, c.UpdatedUtc))
            .ToList();
    }

    public async Task<MaintenanceIndexCacheReportDto> ValidateIndexesAndCachesAsync(bool repair = false)
    {
        await _runGate.WaitAsync();
        try
        {
            if (repair && _billing is not null)
                await _billing.RepairOpenItemsAsync();
            return await ValidateAndRepairIndexesAndCachesAsync(dryRun: !repair);
        }
        finally
        {
            _runGate.Release();
        }
    }

    // ─── Plan Builder ───────────────────────────────────────────────────────

    private async Task<MaintenancePlan> BuildPlanAsync(DateOnly asOfDate, int retentionYears, DateOnly cutoffDate)
    {
        var clients = await ReadCollectionAsync<ClientStorageModel>("clients");
        var bookings = await ReadCollectionAsync<BookingStorageModel>("bookings");
        var cancelled = await ReadCollectionAsync<CancelledBookingStorageModel>("cancelled_bookings");
        var bookingCosts = await ReadCollectionAsync<BookingCostStorageModel>("booking_costs");
        var bookingGuests = await ReadCollectionAsync<BookingGuestStorageModel>("booking_guests");
        var posSales = await ReadCollectionAsync<PosSaleStorageModel>("pos_sales");
        var folios = await ReadCollectionAsync<BillingFolioStorage>(BillingService.FolioCollection);
        var charges = await ReadCollectionAsync<BillingChargeStorage>(BillingService.ChargeCollection);
        var documents = await ReadCollectionAsync<BillingDocumentStorage>(BillingService.DocumentCollection);
        var issued = await ReadCollectionAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection);
        var prepayments = await ReadCollectionAsync<BillingPrepaymentPaymentStorage>(BillingService.PrepaymentPaymentCollection);
        var openItems = await ReadCollectionAsync<BillingOpenItemStorage>(BillingService.OpenItemCollection);
        var debtors = await ReadCollectionAsync<BillingDebtorStorage>(BillingService.DebtorCollection);
        var debtorPayments = await ReadCollectionAsync<BillingDebtorPaymentStorage>(BillingService.DebtorPaymentCollection);
        var dunningDocs = await ReadCollectionAsync<BillingDunningDocumentStorage>(BillingService.DunningDocumentCollection);
        var commissions = await ReadCollectionAsync<ChannelCommissionStorage>(ChannelCommissionService.Collection);
        var groups = await ReadCollectionAsync<GroupFolioStorage>(BillingService.GroupCollection);
        var policyOverrides = await ReadCollectionAsync<PolicyOverrideRef>(CancellationPolicyService.OverrideCollection);
        var payers = await ReadCollectionAsync<BillingPayerStorage>(BillingService.PayerCollection);
        var principals = await ReadCollectionAsync<AccessPrincipal>(AccessDirectory.Collection);

        var allLedger = await _ledger.ReadAllAsync();
        var chart = await _charts.CurrentAsync();

        var existingCarryForward = allLedger
            .Where(e => string.Equals(e.EntryType, "retention_carry_forward", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var ledgerByJournal = allLedger
            .GroupBy(e => e.JournalId ?? e.Id ?? "", StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        // Union-find for multi-booking groups (group invoices / shared GroupKey)
        var bookingIds = bookings.Keys.ToList();
        var parent = bookingIds.ToDictionary(id => id, id => id, StringComparer.OrdinalIgnoreCase);
        string Find(string x)
        {
            while (!string.Equals(parent[x], x, StringComparison.OrdinalIgnoreCase))
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }
        void Union(string a, string b)
        {
            if (!parent.ContainsKey(a) || !parent.ContainsKey(b)) return;
            var ra = Find(a);
            var rb = Find(b);
            if (!string.Equals(ra, rb, StringComparison.OrdinalIgnoreCase))
                parent[rb] = ra;
        }

        // Link bookings that share a multi-booking document or GroupKey
        foreach (var doc in documents.Values)
        {
            var members = new List<string>();
            if (!string.IsNullOrWhiteSpace(doc.BookingId) && parent.ContainsKey(doc.BookingId!))
                members.Add(doc.BookingId!);
            if (doc.BookingIds is not null)
                members.AddRange(doc.BookingIds.Where(id => !string.IsNullOrWhiteSpace(id) && parent.ContainsKey(id)));
            for (var i = 1; i < members.Count; i++)
                Union(members[0], members[i]);
        }

        var bookingsByGroupKey = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (bid, b) in bookings)
        {
            if (!string.IsNullOrWhiteSpace(b.GroupCode))
            {
                if (!bookingsByGroupKey.TryGetValue(b.GroupCode!, out var list))
                    bookingsByGroupKey[b.GroupCode!] = list = [];
                list.Add(bid);
            }
        }
        foreach (var list in bookingsByGroupKey.Values)
            for (var i = 1; i < list.Count; i++)
                Union(list[0], list[i]);

        // Also link continued bookings (room moves)
        foreach (var (bid, b) in bookings)
        {
            if (!string.IsNullOrWhiteSpace(b.ContinuedFromId)) Union(bid, b.ContinuedFromId!);
            if (!string.IsNullOrWhiteSpace(b.ContinuedToId)) Union(bid, b.ContinuedToId!);
        }

        var bookingComponents = bookingIds
            .GroupBy(Find, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(id => id, StringComparer.Ordinal).ToList())
            .OrderBy(g => g[0], StringComparer.Ordinal)
            .ToList();

        var expiredChains = new List<ChainPlan>();
        var allChainReferences = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var blockedItems = new List<MaintenanceBlockedItemDto>();
        var totalEvaluated = 0;

        var consumedCancelled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var consumedPosSales = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var purgedBookingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var purgedPosIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var purgedDocIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var purgedFolioIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var purgedOpenItemIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Evaluate booking chains (single or grouped)
        foreach (var component in bookingComponents)
        {
            totalEvaluated++;
            var memberSet = new HashSet<string>(component, StringComparer.OrdinalIgnoreCase);
            var primaryId = component[0];

            var chainFolios = folios.Where(kv => !string.IsNullOrWhiteSpace(kv.Value.BookingId) && memberSet.Contains(kv.Value.BookingId!)).ToList();
            var folioIdSet = chainFolios.Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var chainCharges = charges.Where(kv =>
                (!string.IsNullOrWhiteSpace(kv.Value.BookingId) && memberSet.Contains(kv.Value.BookingId!))
                || (!string.IsNullOrWhiteSpace(kv.Value.FolioId) && folioIdSet.Contains(kv.Value.FolioId!))).ToList();

            // Documents belonging to this booking component + any credit notes referencing them
            var docIdSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (did, d) in documents)
            {
                if ((!string.IsNullOrWhiteSpace(d.BookingId) && memberSet.Contains(d.BookingId!))
                    || (d.BookingIds is not null && d.BookingIds.Any(id => memberSet.Contains(id)))
                    || (!string.IsNullOrWhiteSpace(d.FolioId) && folioIdSet.Contains(d.FolioId!)))
                    docIdSet.Add(did);
            }
            bool addedDoc;
            do
            {
                addedDoc = false;
                foreach (var (did, d) in documents)
                {
                    if (!docIdSet.Contains(did)
                        && !string.IsNullOrWhiteSpace(d.RelatedDocumentId)
                        && docIdSet.Contains(d.RelatedDocumentId!))
                    {
                        docIdSet.Add(did);
                        addedDoc = true;
                    }
                }
            } while (addedDoc);

            var chainDocs = documents.Where(kv => docIdSet.Contains(kv.Key)).ToList();
            var chainIssued = issued.Where(kv => docIdSet.Contains(kv.Key)).ToList();
            var chainPrepays = prepayments.Where(kv =>
                (!string.IsNullOrWhiteSpace(kv.Value.BookingId) && memberSet.Contains(kv.Value.BookingId!))
                || (!string.IsNullOrWhiteSpace(kv.Value.DocumentId) && docIdSet.Contains(kv.Value.DocumentId!))).ToList();
            var chainOpenItems = openItems.Where(kv =>
                (!string.IsNullOrWhiteSpace(kv.Value.BookingId) && memberSet.Contains(kv.Value.BookingId!))
                || (!string.IsNullOrWhiteSpace(kv.Value.InvoiceId) && docIdSet.Contains(kv.Value.InvoiceId!))).ToList();
            var chainDunning = dunningDocs.Where(kv =>
                (!string.IsNullOrWhiteSpace(kv.Value.BookingId) && memberSet.Contains(kv.Value.BookingId!))
                || (!string.IsNullOrWhiteSpace(kv.Value.InvoiceId) && docIdSet.Contains(kv.Value.InvoiceId!))).ToList();
            var chainCancelled = cancelled.Where(kv => !string.IsNullOrWhiteSpace(kv.Value.BookingId) && memberSet.Contains(kv.Value.BookingId!)).ToList();
            var chainCosts = bookingCosts.Where(kv => !string.IsNullOrWhiteSpace(kv.Value.BookingId) && memberSet.Contains(kv.Value.BookingId!)).ToList();
            var chainGuests = bookingGuests.Where(kv => !string.IsNullOrWhiteSpace(kv.Value.BookingId) && memberSet.Contains(kv.Value.BookingId!)).ToList();
            var chainPos = posSales.Where(kv => !string.IsNullOrWhiteSpace(kv.Value.BookingId) && memberSet.Contains(kv.Value.BookingId!)).ToList();

            foreach (var c in chainCancelled) consumedCancelled.Add(c.Key);
            foreach (var p in chainPos) consumedPosSales.Add(p.Key);

            var groupKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var bid in component)
                if (!string.IsNullOrWhiteSpace(bookings[bid].GroupCode))
                    groupKeys.Add(bookings[bid].GroupCode!);
            foreach (var (_, d) in chainDocs)
                if (!string.IsNullOrWhiteSpace(d.GroupKey))
                    groupKeys.Add(d.GroupKey!);

            var chainGroups = groups.Where(kv =>
                (!string.IsNullOrWhiteSpace(kv.Value.LeadBookingId) && memberSet.Contains(kv.Value.LeadBookingId!))
                || (!string.IsNullOrWhiteSpace(kv.Value.GroupKey) && groupKeys.Contains(kv.Value.GroupKey!))).ToList();

            var extRefs = component
                .Select(bid => bookings[bid].ExternalReference)
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var chainCommissions = commissions.Where(kv =>
                (!string.IsNullOrWhiteSpace(kv.Value.GroupKey) && groupKeys.Contains(kv.Value.GroupKey!))
                || (!string.IsNullOrWhiteSpace(kv.Value.ExternalReference) && extRefs.Contains(kv.Value.ExternalReference!))).ToList();

            var chainPolicyOverrides = policyOverrides.Where(kv =>
                !string.IsNullOrWhiteSpace(kv.Value.BookingId)
                && memberSet.Contains(kv.Value.BookingId!)).ToList();

            // Debtor payments that belong exclusively to invoices in this chain
            var chainDebtorPayments = debtorPayments.Where(kv =>
                kv.Value.Allocations.Count > 0
                && Math.Abs(kv.Value.Unallocated) < 0.01m
                && kv.Value.Allocations.All(a => !string.IsNullOrWhiteSpace(a.InvoiceId) && docIdSet.Contains(a.InvoiceId!))).ToList();

            // Collect all ledger entries tied to this chain (whole journals!)
            var sourceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in docIdSet) sourceIds.Add(id);
            foreach (var p in chainPrepays) sourceIds.Add(p.Key);
            foreach (var p in chainPos) sourceIds.Add(p.Key);
            foreach (var dp in chainDebtorPayments) sourceIds.Add(dp.Key);

            var chainJournalIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in allLedger)
            {
                if (string.Equals(e.EntryType, "retention_carry_forward", StringComparison.OrdinalIgnoreCase))
                    continue;
                if ((!string.IsNullOrWhiteSpace(e.BookingId) && memberSet.Contains(e.BookingId!))
                    || (!string.IsNullOrWhiteSpace(e.SourceId) && sourceIds.Contains(e.SourceId!)))
                {
                    chainJournalIds.Add(e.JournalId ?? e.Id ?? "");
                }
            }

            var chainLedger = new List<LedgerEntry>();
            foreach (var jid in chainJournalIds)
                if (ledgerByJournal.TryGetValue(jid, out var lines))
                    chainLedger.AddRange(lines);

            // Compute last activity date across every record in the chain
            var lastActivity = ComputeBookingChainLastActivity(
                component.Select(bid => bookings[bid]),
                chainCancelled.Select(kv => kv.Value),
                chainCosts.Select(kv => kv.Value),
                chainFolios.Select(kv => kv.Value),
                chainDocs.Select(kv => kv.Value),
                chainIssued.Select(kv => kv.Value),
                chainPrepays.Select(kv => kv.Value),
                chainOpenItems.Select(kv => kv.Value),
                chainDebtorPayments.Select(kv => kv.Value),
                chainDunning.Select(kv => kv.Value),
                chainCommissions.Select(kv => kv.Value),
                chainPos.Select(kv => kv.Value),
                chainLedger);

            var records = new List<(string Collection, string Id)>();
            foreach (var bid in component) records.Add(("bookings", bid));
            foreach (var kv in chainCancelled) records.Add(("cancelled_bookings", kv.Key));
            foreach (var kv in chainCosts) records.Add(("booking_costs", kv.Key));
            foreach (var kv in chainGuests) records.Add(("booking_guests", kv.Key));
            foreach (var kv in chainPos) records.Add(("pos_sales", kv.Key));
            foreach (var kv in chainFolios) records.Add((BillingService.FolioCollection, kv.Key));
            foreach (var kv in chainCharges) records.Add((BillingService.ChargeCollection, kv.Key));
            foreach (var kv in chainDocs) records.Add((BillingService.DocumentCollection, kv.Key));
            foreach (var kv in chainIssued) records.Add((BillingService.IssuedCollection, kv.Key));
            foreach (var kv in chainPrepays) records.Add((BillingService.PrepaymentPaymentCollection, kv.Key));
            foreach (var kv in chainOpenItems) records.Add((BillingService.OpenItemCollection, kv.Key));
            foreach (var kv in chainDebtorPayments) records.Add((BillingService.DebtorPaymentCollection, kv.Key));
            foreach (var kv in chainDunning) records.Add((BillingService.DunningDocumentCollection, kv.Key));
            foreach (var kv in chainCommissions) records.Add((ChannelCommissionService.Collection, kv.Key));
            foreach (var kv in chainGroups) records.Add((BillingService.GroupCollection, kv.Key));
            foreach (var kv in chainPolicyOverrides) records.Add((CancellationPolicyService.OverrideCollection, kv.Key));

            RememberChainReferences($"{MaintenanceChainKind.Booking}:{primaryId}", component,
                records.Select(r => r.Id),
                chainLedger, allChainReferences);

            if (lastActivity is null || lastActivity.Value >= cutoffDate)
                continue; // Not expired yet

            // Chain is older than retention period — check if anything blocks purging!
            var summary = BuildBookingSummary(primaryId, bookings[primaryId], component.Count);
            var blockReason = EvaluateBookingChainBlock(
                asOfDate, component, bookings, chainDocs, chainOpenItems, debtors, chainLedger, chart, out var openBalance);

            if (blockReason is not null)
            {
                blockedItems.Add(new MaintenanceBlockedItemDto(
                    MaintenanceChainKind.Booking, primaryId, summary, blockReason, openBalance, lastActivity));
                continue;
            }

            expiredChains.Add(new ChainPlan(
                Key: $"{MaintenanceChainKind.Booking}:{primaryId}",
                Kind: MaintenanceChainKind.Booking,
                PrimaryId: primaryId,
                Summary: summary,
                LastActivityDate: lastActivity.Value,
                BookingIds: component,
                RecordsToDelete: records,
                LedgerEntries: chainLedger));

            foreach (var bid in component) purgedBookingIds.Add(bid);
            foreach (var kv in chainPos) purgedPosIds.Add(kv.Key);
            foreach (var id in docIdSet) purgedDocIds.Add(id);
            foreach (var id in folioIdSet) purgedFolioIds.Add(id);
            foreach (var kv in chainOpenItems) purgedOpenItemIds.Add(kv.Key);
        }

        // 2. Standalone cancelled bookings (not linked to any remaining booking)
        foreach (var (cid, cb) in cancelled.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (consumedCancelled.Contains(cid))
                continue;
            totalEvaluated++;

            var chainLedger = !string.IsNullOrWhiteSpace(cb.BookingId)
                ? allLedger.Where(e => string.Equals(e.BookingId, cb.BookingId, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(e.EntryType, "retention_carry_forward", StringComparison.OrdinalIgnoreCase)).ToList()
                : [];

            RememberChainReferences($"{MaintenanceChainKind.CancelledBooking}:{cid}",
                string.IsNullOrWhiteSpace(cb.BookingId) ? [] : [cb.BookingId!], [cid], chainLedger, allChainReferences);

            var lastActivity = MaxDate(
                cb.DepartureDate,
                cb.ArrivalDate,
                cb.CancelledAt.HasValue ? DateOnly.FromDateTime(cb.CancelledAt.Value) : null,
                chainLedger.Count > 0 ? DateOnly.FromDateTime(chainLedger.Max(e => e.Timestamp)) : null);

            if (lastActivity is null || lastActivity.Value >= cutoffDate)
                continue;

            var openDue = chainLedger.Count > 0 ? BookingLedgerTotals.From(chainLedger, chart).OpenDue : 0m;
            var summary = $"Cancelled booking {cid} ({cb.ArrivalDate:yyyy-MM-dd}..{cb.DepartureDate:yyyy-MM-dd})";
            if (Math.Abs(openDue) >= 0.01m)
            {
                blockedItems.Add(new MaintenanceBlockedItemDto(
                    MaintenanceChainKind.CancelledBooking, cid, summary, "non-zero-booking-balance", openDue, lastActivity));
                continue;
            }

            expiredChains.Add(new ChainPlan(
                Key: $"{MaintenanceChainKind.CancelledBooking}:{cid}",
                Kind: MaintenanceChainKind.CancelledBooking,
                PrimaryId: cid,
                Summary: summary,
                LastActivityDate: lastActivity.Value,
                BookingIds: string.IsNullOrWhiteSpace(cb.BookingId) ? [] : [cb.BookingId!],
                RecordsToDelete: [("cancelled_bookings", cid)],
                LedgerEntries: chainLedger));
        }

        // 3. Standalone POS sales (grouped with reversals)
        var visitedPos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (sid, sale) in posSales.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (consumedPosSales.Contains(sid) || visitedPos.Contains(sid))
                continue;
            totalEvaluated++;

            var saleGroupIds = new List<string> { sid };
            visitedPos.Add(sid);
            if (!string.IsNullOrWhiteSpace(sale.ReversesId) && posSales.ContainsKey(sale.ReversesId!) && visitedPos.Add(sale.ReversesId!))
                saleGroupIds.Add(sale.ReversesId!);
            if (!string.IsNullOrWhiteSpace(sale.ReversedById) && posSales.ContainsKey(sale.ReversedById!) && visitedPos.Add(sale.ReversedById!))
                saleGroupIds.Add(sale.ReversedById!);

            var saleIdSet = saleGroupIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var saleJournalIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in allLedger)
            {
                if (string.Equals(e.EntryType, "retention_carry_forward", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrWhiteSpace(e.SourceId) && saleIdSet.Contains(e.SourceId!))
                    saleJournalIds.Add(e.JournalId ?? e.Id ?? "");
            }

            var chainLedger = new List<LedgerEntry>();
            foreach (var jid in saleJournalIds)
                if (ledgerByJournal.TryGetValue(jid, out var lines))
                    chainLedger.AddRange(lines);

            RememberChainReferences($"{MaintenanceChainKind.PosSale}:{sid}", [], saleGroupIds, chainLedger, allChainReferences);

            var maxSaleDate = saleGroupIds
                .Select(id => posSales[id].Date)
                .Where(d => d.HasValue)
                .Select(d => d!.Value)
                .DefaultIfEmpty()
                .Max();
            DateOnly? saleDateOpt = maxSaleDate == default ? null : maxSaleDate;
            DateOnly? ledgerDateOpt = chainLedger.Count > 0 ? DateOnly.FromDateTime(chainLedger.Max(e => e.Timestamp)) : null;
            var lastActivity = MaxDate(saleDateOpt, ledgerDateOpt);

            if (lastActivity is null || lastActivity.Value >= cutoffDate)
                continue;

            var summary = $"POS sale {sid} ({sale.Description ?? "sale"}, {sale.Date:yyyy-MM-dd})";
            if (string.Equals(sale.Settlement, "unpaid", StringComparison.OrdinalIgnoreCase)
                || string.Equals(sale.Settlement, "open", StringComparison.OrdinalIgnoreCase))
            {
                blockedItems.Add(new MaintenanceBlockedItemDto(
                    MaintenanceChainKind.PosSale, sid, summary, "unpaid-pos-sale", (decimal)(sale.Amount ?? 0), lastActivity));
                continue;
            }

            expiredChains.Add(new ChainPlan(
                Key: $"{MaintenanceChainKind.PosSale}:{sid}",
                Kind: MaintenanceChainKind.PosSale,
                PrimaryId: sid,
                Summary: summary,
                LastActivityDate: lastActivity.Value,
                BookingIds: [],
                RecordsToDelete: saleGroupIds.Select(id => ("pos_sales", id)).ToList(),
                LedgerEntries: chainLedger));

            foreach (var id in saleGroupIds) purgedPosIds.Add(id);
        }

        // 4. Preview which guests would be unreferenced after all expired chains are removed
        var remainingReferencedClients = ComputeReferencedClientIds(
            bookings.Where(kv => !purgedBookingIds.Contains(kv.Key)),
            cancelled.Where(kv => !consumedCancelled.Contains(kv.Key) && !expiredChains.Any(c => c.Kind == MaintenanceChainKind.CancelledBooking && c.PrimaryId == kv.Key)),
            bookingGuests.Where(kv => string.IsNullOrWhiteSpace(kv.Value.BookingId) || !purgedBookingIds.Contains(kv.Value.BookingId!)),
            posSales.Where(kv => !purgedPosIds.Contains(kv.Key)),
            folios.Where(kv => !purgedFolioIds.Contains(kv.Key)),
            documents.Where(kv => !purgedDocIds.Contains(kv.Key)),
            openItems.Where(kv => !purgedOpenItemIds.Contains(kv.Key)),
            payers,
            principals);

        var guestsToRemove = new List<MaintenanceGuestCandidateDto>();
        var guestsKeptCount = 0;
        foreach (var (cid, client) in clients.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (remainingReferencedClients.Contains(cid))
            {
                guestsKeptCount++;
            }
            else
            {
                var name = string.Join(" ", new[] { client.FirstName, client.LastName }.Where(s => !string.IsNullOrWhiteSpace(s)));
                guestsToRemove.Add(new MaintenanceGuestCandidateDto(
                    cid,
                    string.IsNullOrWhiteSpace(name) ? cid : name,
                    "no-remaining-references"));
            }
        }

        return new MaintenancePlan(
            TotalChainsEvaluated: totalEvaluated,
            ExpiredChains: expiredChains,
            BlockedItems: blockedItems,
            GuestsToRemove: guestsToRemove,
            GuestsKeptCount: guestsKeptCount,
            ExistingCarryForwardEntries: existingCarryForward) with { AllChainReferences = allChainReferences };
    }

    private static DateOnly? ComputeBookingChainLastActivity(
        IEnumerable<BookingStorageModel> bookings,
        IEnumerable<CancelledBookingStorageModel> cancelled,
        IEnumerable<BookingCostStorageModel> costs,
        IEnumerable<BillingFolioStorage> folios,
        IEnumerable<BillingDocumentStorage> docs,
        IEnumerable<BillingIssuedSnapshotStorage> issued,
        IEnumerable<BillingPrepaymentPaymentStorage> prepays,
        IEnumerable<BillingOpenItemStorage> openItems,
        IEnumerable<BillingDebtorPaymentStorage> debtorPayments,
        IEnumerable<BillingDunningDocumentStorage> dunningDocs,
        IEnumerable<ChannelCommissionStorage> commissions,
        IEnumerable<PosSaleStorageModel> posSales,
        IEnumerable<LedgerEntry> ledger)
    {
        DateOnly? max = null;
        void Consider(DateOnly? d)
        {
            if (d.HasValue && (!max.HasValue || d.Value > max.Value))
                max = d.Value;
        }
        void ConsiderUtc(DateTime? dt)
        {
            if (dt.HasValue && dt.Value != default)
                Consider(DateOnly.FromDateTime(dt.Value));
        }

        foreach (var b in bookings)
        {
            Consider(b.DepartureDate);
            Consider(b.ActualDepartureDate);
            Consider(b.ArrivalDate);
            Consider(b.ActualArrivalDate);
            ConsiderUtc(b.SettlementDate);
            ConsiderUtc(b.DeletedAt);
            ConsiderUtc(b.EntryTime);
        }
        foreach (var c in cancelled)
        {
            Consider(c.DepartureDate);
            Consider(c.ArrivalDate);
            ConsiderUtc(c.CancelledAt);
        }
        foreach (var cost in costs) ConsiderUtc(cost.DeletedAt);
        foreach (var f in folios) ConsiderUtc(f.CreatedUtc);
        foreach (var d in docs)
        {
            ConsiderUtc(d.CreatedUtc);
            ConsiderUtc(d.IssuedUtc);
            Consider(d.DueDate);
            Consider(d.DepartureDate);
        }
        foreach (var iss in issued)
        {
            ConsiderUtc(iss.IssuedUtc);
            Consider(iss.DueDate);
            Consider(iss.DepartureDate);
        }
        foreach (var p in prepays) ConsiderUtc(p.PostedUtc);
        foreach (var oi in openItems)
        {
            Consider(oi.IssueDate);
            Consider(oi.DueDate);
            ConsiderUtc(oi.LastDunnedUtc);
            foreach (var a in oi.Allocations) ConsiderUtc(a.AllocatedUtc);
            foreach (var h in oi.DunningHistory) Consider(h.Date);
        }
        foreach (var dp in debtorPayments) ConsiderUtc(dp.PostedUtc);
        foreach (var dd in dunningDocs)
        {
            Consider(dd.IssueDate);
            Consider(dd.DueDate);
            ConsiderUtc(dd.CreatedUtc);
            ConsiderUtc(dd.SentUtc);
        }
        foreach (var cm in commissions) ConsiderUtc(cm.UpdatedUtc);
        foreach (var ps in posSales) Consider(ps.Date);
        foreach (var l in ledger) ConsiderUtc(l.Timestamp);

        return max;
    }

    private static string? EvaluateBookingChainBlock(
        DateOnly asOfDate,
        List<string> component,
        Dictionary<string, BookingStorageModel> bookings,
        List<KeyValuePair<string, BillingDocumentStorage>> docs,
        List<KeyValuePair<string, BillingOpenItemStorage>> openItems,
        Dictionary<string, BillingDebtorStorage> debtors,
        List<LedgerEntry> ledger,
        AccountChart chart,
        out decimal? openBalance)
    {
        openBalance = null;

        foreach (var bid in component)
        {
            var b = bookings[bid];
            if (string.Equals(b.Status, "CheckedIn", StringComparison.OrdinalIgnoreCase)
                || (b.DepartureDate.HasValue && b.DepartureDate.Value >= asOfDate))
                return "active-stay";
        }

        // Open items (debtor receivables / disputes)
        var unpaidOpenAmount = openItems.Sum(kv => kv.Value.OpenAmount);
        if (Math.Abs(unpaidOpenAmount) >= 0.01m)
        {
            openBalance = unpaidOpenAmount;
            return "unpaid-open-item";
        }

        if (openItems.Any(kv => kv.Value.DunningPaused))
            return "open-dispute-dunning-paused";

        foreach (var (_, oi) in openItems)
        {
            if (!string.IsNullOrWhiteSpace(oi.DebtorId)
                && debtors.TryGetValue(oi.DebtorId!, out var debtor)
                && debtor.DunningPaused)
                return "open-dispute-debtor-paused";
        }

        // Draft documents
        if (docs.Any(kv => string.Equals(kv.Value.State, BillingDocumentState.Draft, StringComparison.OrdinalIgnoreCase)))
            return "draft-billing-document";

        // Stay receivable balance on the ledger
        var bookingLedger = ledger.Where(e => !string.IsNullOrWhiteSpace(e.BookingId)).ToList();
        if (bookingLedger.Count > 0)
        {
            var openDue = BookingLedgerTotals.From(bookingLedger, chart).OpenDue;
            if (Math.Abs(openDue) >= 0.01m)
            {
                openBalance = openDue;
                return "non-zero-booking-balance";
            }
        }

        return null;
    }

    private static HashSet<string> ComputeReferencedClientIds(
        IEnumerable<KeyValuePair<string, BookingStorageModel>> bookings,
        IEnumerable<KeyValuePair<string, CancelledBookingStorageModel>> cancelled,
        IEnumerable<KeyValuePair<string, BookingGuestStorageModel>> bookingGuests,
        IEnumerable<KeyValuePair<string, PosSaleStorageModel>> posSales,
        IEnumerable<KeyValuePair<string, BillingFolioStorage>> folios,
        IEnumerable<KeyValuePair<string, BillingDocumentStorage>> docs,
        IEnumerable<KeyValuePair<string, BillingOpenItemStorage>> openItems,
        Dictionary<string, BillingPayerStorage> payers,
        Dictionary<string, AccessPrincipal> principals)
    {
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var referencedPayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (_, b) in bookings)
        {
            if (!string.IsNullOrWhiteSpace(b.ClientId)) referenced.Add(b.ClientId!);
            if (!string.IsNullOrWhiteSpace(b.BookerId)) referenced.Add(b.BookerId!);
            if (!string.IsNullOrWhiteSpace(b.DefaultBillingPayerId)) referencedPayers.Add(b.DefaultBillingPayerId!);
            if (b.BillingPayerIds is not null)
                foreach (var pid in b.BillingPayerIds)
                    if (!string.IsNullOrWhiteSpace(pid)) referencedPayers.Add(pid);
            if (b.BillingParties is not null)
                foreach (var party in b.BillingParties)
                {
                    if (!string.IsNullOrWhiteSpace(party.ClientId)) referenced.Add(party.ClientId!);
                    if (!string.IsNullOrWhiteSpace(party.PayerId)) referencedPayers.Add(party.PayerId!);
                }
        }

        foreach (var (_, cb) in cancelled)
            if (!string.IsNullOrWhiteSpace(cb.ClientId)) referenced.Add(cb.ClientId!);

        foreach (var (_, bg) in bookingGuests)
            if (!string.IsNullOrWhiteSpace(bg.ClientId)) referenced.Add(bg.ClientId!);

        foreach (var (_, ps) in posSales)
            if (!string.IsNullOrWhiteSpace(ps.ClientId)) referenced.Add(ps.ClientId!);

        foreach (var (_, f) in folios)
            if (!string.IsNullOrWhiteSpace(f.PayerId)) referencedPayers.Add(f.PayerId!);

        foreach (var (_, d) in docs)
            if (!string.IsNullOrWhiteSpace(d.PayerId)) referencedPayers.Add(d.PayerId!);

        foreach (var (_, oi) in openItems)
            if (!string.IsNullOrWhiteSpace(oi.PayerId)) referencedPayers.Add(oi.PayerId!);

        foreach (var pid in referencedPayers)
        {
            if (payers.TryGetValue(pid, out var payer) && !string.IsNullOrWhiteSpace(payer.ClientId))
                referenced.Add(payer.ClientId!);
        }

        foreach (var (_, p) in principals)
            if (!string.IsNullOrWhiteSpace(p.ClientId)) referenced.Add(p.ClientId!);

        return referenced;
    }

    // ─── Purge Execution ────────────────────────────────────────────────────

    private async Task<int> PurgeChainRecordsAsync(ChainPlan chain)
    {
        var deleted = 0;
        foreach (var (collection, id) in chain.RecordsToDelete)
        {
            await _store.DeleteAsync(collection, id);
            deleted++;
        }

        // Remove per-booking ledger index and open-due cache directories
        foreach (var bid in chain.BookingIds)
        {
            var bookingDir = Path.Combine(_dataRoot, "bookings", bid);
            if (Directory.Exists(bookingDir))
            {
                try { Directory.Delete(bookingDir, recursive: true); }
                catch (Exception ex) { _logger.LogWarning(ex, "Could not delete booking index directory {Dir}", bookingDir); }
            }
        }

        return deleted;
    }

    private async Task<(int Removed, int CarryForwardWritten, List<int> FiscalYears)> PurgeLedgerAndWriteCarryForwardAsync(
        List<ChainPlan> batchChains,
        List<LedgerEntry> existingCarryForward)
    {
        var toPurge = new List<LedgerEntry>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chain in batchChains)
        {
            foreach (var entry in chain.LedgerEntries)
            {
                if (!string.IsNullOrWhiteSpace(entry.Id) && seenIds.Add(entry.Id!))
                    toPurge.Add(entry);
            }
        }

        if (toPurge.Count == 0)
            return (0, 0, []);

        var cfPlan = ComputeCarryForwardPlan(batchChains, existingCarryForward);
        var affectedYears = cfPlan.Keys.OrderBy(y => y).ToList();

        // Also purge any existing carry-forward entries for affected years so each fiscal year has ONE consolidated carry-forward journal
        var idsToRemove = new HashSet<string>(seenIds, StringComparer.Ordinal);
        foreach (var cf in existingCarryForward)
        {
            if (affectedYears.Contains(cf.Timestamp.Year) && !string.IsNullOrWhiteSpace(cf.Id))
                idsToRemove.Add(cf.Id!);
        }

        var removed = 0;
        if (_ledger is ILedgerMaintenance maintenance)
            removed = await maintenance.PurgeEntriesAsync(idsToRemove);

        var written = 0;
        foreach (var year in affectedYears)
        {
            var lines = cfPlan[year];
            if (lines.Count == 0)
                continue;

            var cfDate = new DateTime(year, 12, 31, 23, 59, 59, DateTimeKind.Utc);
            var journalId = $"cf-{year}";
            foreach (var line in lines)
            {
                var entry = new LedgerEntry
                {
                    Timestamp = cfDate,
                    EntryType = "retention_carry_forward",
                    JournalId = journalId,
                    AccountCode = line.AccountCode,
                    AccountGroup = line.AccountGroup,
                    Debit = line.Debit,
                    Credit = line.Credit,
                    DebtorId = line.DebtorId,
                    SourceType = "maintenance-carry-forward",
                    SourceId = journalId,
                    Amount = line.Debit - line.Credit,
                    Status = "completed",
                    CreatedBy = "data-maintenance",
                    Notes = $"Carried-forward opening balance for purged fiscal year {year}",
                    IdempotencyKey = $"maintenance:cf:{year}:{line.AccountCode}:{line.DebtorId ?? ""}"
                };
                await _ledger.AppendEntryAsync(cfDate, entry);
                written++;
            }
        }

        return (removed, written, affectedYears);
    }

    private static Dictionary<int, List<CarryForwardLine>> ComputeCarryForwardPlan(
        List<ChainPlan> chains,
        List<LedgerEntry> existingCarryForward)
    {
        // Group purged entries by journal's fiscal year so every journal stays intact in one fiscal year
        var entriesByYear = new Dictionary<int, List<LedgerEntry>>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var chain in chains)
        {
            foreach (var journal in chain.LedgerEntries.GroupBy(e => e.JournalId ?? e.Id ?? "", StringComparer.Ordinal))
            {
                var year = journal.First().Timestamp.Year;
                if (!entriesByYear.TryGetValue(year, out var list))
                    entriesByYear[year] = list = [];
                foreach (var e in journal)
                {
                    if (string.IsNullOrWhiteSpace(e.Id) || seenIds.Add(e.Id!))
                        list.Add(e);
                }
            }
        }

        // Merge any existing carry-forward entries for those same fiscal years
        foreach (var cf in existingCarryForward)
        {
            var year = cf.Timestamp.Year;
            if (entriesByYear.TryGetValue(year, out var list))
                list.Add(cf);
        }

        var result = new Dictionary<int, List<CarryForwardLine>>();
        foreach (var (year, entries) in entriesByYear)
        {
            var lines = new List<CarryForwardLine>();
            var grouped = entries.GroupBy(e => (
                AccountCode: e.AccountCode ?? "",
                AccountGroup: e.AccountGroup ?? "",
                DebtorId: string.IsNullOrWhiteSpace(e.DebtorId) ? null : e.DebtorId));

            foreach (var g in grouped.OrderBy(x => x.Key.AccountCode, StringComparer.Ordinal).ThenBy(x => x.Key.DebtorId ?? "", StringComparer.Ordinal))
            {
                var net = g.Sum(e => e.Debit) - g.Sum(e => e.Credit);
                net = Math.Round(net, 2, MidpointRounding.AwayFromZero);
                if (Math.Abs(net) < 0.005m)
                    continue;

                lines.Add(new CarryForwardLine(
                    g.Key.AccountCode,
                    g.Key.AccountGroup,
                    g.Key.DebtorId,
                    Debit: net > 0 ? net : 0m,
                    Credit: net < 0 ? -net : 0m));
            }

            result[year] = lines;
        }

        return result;
    }

    private async Task<(int Removed, int Kept)> PurgeUnreferencedGuestsAndPartiesAsync()
    {
        var clients = await ReadCollectionAsync<ClientStorageModel>("clients");
        var bookings = await ReadCollectionAsync<BookingStorageModel>("bookings");
        var cancelled = await ReadCollectionAsync<CancelledBookingStorageModel>("cancelled_bookings");
        var bookingGuests = await ReadCollectionAsync<BookingGuestStorageModel>("booking_guests");
        var posSales = await ReadCollectionAsync<PosSaleStorageModel>("pos_sales");
        var folios = await ReadCollectionAsync<BillingFolioStorage>(BillingService.FolioCollection);
        var docs = await ReadCollectionAsync<BillingDocumentStorage>(BillingService.DocumentCollection);
        var openItems = await ReadCollectionAsync<BillingOpenItemStorage>(BillingService.OpenItemCollection);
        var payers = await ReadCollectionAsync<BillingPayerStorage>(BillingService.PayerCollection);
        var principals = await ReadCollectionAsync<AccessPrincipal>(AccessDirectory.Collection);

        var referencedClients = ComputeReferencedClientIds(
            bookings, cancelled, bookingGuests, posSales, folios, docs, openItems, payers, principals);

        var removed = 0;
        var kept = 0;
        foreach (var (cid, _) in clients)
        {
            if (referencedClients.Contains(cid))
            {
                kept++;
            }
            else
            {
                await _store.DeleteAsync("clients", cid);
                removed++;
            }
        }

        // Also remove unreferenced billing_payers whose ClientId was removed or has no remaining references
        var referencedPayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, b) in bookings)
        {
            if (!string.IsNullOrWhiteSpace(b.DefaultBillingPayerId)) referencedPayers.Add(b.DefaultBillingPayerId!);
            if (b.BillingPayerIds is not null) foreach (var id in b.BillingPayerIds) if (!string.IsNullOrWhiteSpace(id)) referencedPayers.Add(id);
            if (b.BillingParties is not null) foreach (var p in b.BillingParties) if (!string.IsNullOrWhiteSpace(p.PayerId)) referencedPayers.Add(p.PayerId!);
        }
        foreach (var (_, f) in folios) if (!string.IsNullOrWhiteSpace(f.PayerId)) referencedPayers.Add(f.PayerId!);
        foreach (var (_, d) in docs) if (!string.IsNullOrWhiteSpace(d.PayerId)) referencedPayers.Add(d.PayerId!);
        foreach (var (_, oi) in openItems) if (!string.IsNullOrWhiteSpace(oi.PayerId)) referencedPayers.Add(oi.PayerId!);
        var debtors = await ReadCollectionAsync<BillingDebtorStorage>(BillingService.DebtorCollection);
        foreach (var (_, dbt) in debtors) if (!string.IsNullOrWhiteSpace(dbt.PayerId)) referencedPayers.Add(dbt.PayerId!);

        foreach (var (pid, _) in payers)
        {
            if (!referencedPayers.Contains(pid))
                await _store.DeleteAsync(BillingService.PayerCollection, pid);
        }

        return (removed, kept);
    }

    // ─── Index & Cache Validation and Rebuild ───────────────────────────────

    private async Task<MaintenanceIndexCacheReportDto> ValidateAndRepairIndexesAndCachesAsync(bool dryRun)
    {
        var issues = new List<MaintenanceIndexIssueDto>();
        var collectionsChecked = 0;
        var missingIndex = 0;
        var orphanedIndex = 0;
        var staleCaches = 0;
        var bookingLedgerIssues = 0;
        var fixedCount = 0;

        // 1. Validate collection _index.json and _cache.json
        var collectionsRoot = Path.Combine(_dataRoot, "collections");
        if (Directory.Exists(collectionsRoot))
        {
            foreach (var collectionDir in Directory.EnumerateDirectories(collectionsRoot).OrderBy(d => d, StringComparer.Ordinal))
            {
                var collectionName = Path.GetFileName(collectionDir);
                collectionsChecked++;

                var actualFiles = EnumerateCollectionDocumentFiles(collectionDir);
                var actualIds = actualFiles
                    .Select(f => Path.GetFileNameWithoutExtension(f))
                    .ToHashSet(StringComparer.Ordinal);

                // Validate _index.json
                var indexPath = Path.Combine(collectionDir, StoreLayout.IndexFileName);
                var indexDict = ReadIndexDictionary(collectionName, indexPath);
                var indexedIds = new HashSet<string>(StringComparer.Ordinal);
                var orphanedKeys = new List<string>();

                foreach (var (key, id) in indexDict)
                {
                    if (string.Equals(key, "_metadata", StringComparison.Ordinal))
                        continue;
                    if (string.IsNullOrWhiteSpace(id) || !actualIds.Contains(id))
                    {
                        orphanedKeys.Add(key);
                        orphanedIndex++;
                        issues.Add(new MaintenanceIndexIssueDto(
                            "orphaned-index-entry", collectionName, id,
                            $"Index key '{key}' points to missing document '{id}'.",
                            Fixed: !dryRun));
                    }
                    else
                    {
                        indexedIds.Add(id);
                    }
                }

                var missingIds = actualIds.Where(id => !indexedIds.Contains(id)).OrderBy(id => id, StringComparer.Ordinal).ToList();
                foreach (var id in missingIds)
                {
                    missingIndex++;
                    issues.Add(new MaintenanceIndexIssueDto(
                        "missing-index-entry", collectionName, id,
                        $"Document '{id}.json' exists on disk but is missing from _index.json.",
                        Fixed: !dryRun));
                }

                if (!dryRun && (orphanedKeys.Count > 0 || missingIds.Count > 0))
                {
                    foreach (var key in orphanedKeys)
                        indexDict.Remove(key);
                    foreach (var id in missingIds)
                        indexDict[id] = id;
                    WriteIndexDictionary(collectionName, indexPath, indexDict);
                    fixedCount += orphanedKeys.Count + missingIds.Count;
                }

                // Validate _cache.json if present
                var cachePath = Path.Combine(collectionDir, StoreLayout.CacheFileName);
                if (File.Exists(cachePath))
                {
                    if (!IsCollectionCacheFresh(collectionName, cachePath, actualFiles))
                    {
                        staleCaches++;
                        issues.Add(new MaintenanceIndexIssueDto(
                            "stale-collection-cache", collectionName, null,
                            $"Collection read cache '_cache.json' is stale or unreadable.",
                            Fixed: !dryRun));
                        if (!dryRun)
                        {
                            try { File.Delete(cachePath); fixedCount++; }
                            catch (Exception ex) { _logger.LogWarning(ex, "Could not delete stale cache {Path}", cachePath); }
                        }
                    }
                }
            }
        }

        // 2. Validate per-booking _ledger_index.json against actual ledger entries
        var bookings = await ReadCollectionAsync<BookingStorageModel>("bookings");
        var allLedger = await _ledger.ReadAllAsync();
        var ledgerIdsByBooking = allLedger
            .Where(e => !string.IsNullOrWhiteSpace(e.BookingId) && !string.IsNullOrWhiteSpace(e.Id))
            .GroupBy(e => e.BookingId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.Select(e => e.Id!).Distinct(StringComparer.Ordinal).ToList(),
                StringComparer.OrdinalIgnoreCase);

        var bookingsDirRoot = Path.Combine(_dataRoot, "bookings");
        var existingBookingIndexDirs = Directory.Exists(bookingsDirRoot)
            ? Directory.EnumerateDirectories(bookingsDirRoot).Select(Path.GetFileName).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var bid in existingBookingIndexDirs.OrderBy(id => id, StringComparer.Ordinal))
        {
            var hasBooking = bookings.ContainsKey(bid);
            var hasLedger = ledgerIdsByBooking.TryGetValue(bid, out var actualEntryIds) && actualEntryIds.Count > 0;

            if (!hasBooking && !hasLedger)
            {
                bookingLedgerIssues++;
                issues.Add(new MaintenanceIndexIssueDto(
                    "orphaned-booking-ledger-index", bid, null,
                    $"Booking index directory exists for removed booking '{bid}'.",
                    Fixed: !dryRun));
                if (!dryRun)
                {
                    try { Directory.Delete(Path.Combine(bookingsDirRoot, bid), recursive: true); fixedCount++; }
                    catch (Exception ex) { _logger.LogWarning(ex, "Could not delete orphaned booking index dir {BookingId}", bid); }
                }
                continue;
            }

            var storedIds = await _ledgerIndex.ReadIfPresentAsync(bid);
            if (storedIds is not null)
            {
                var expectedSet = (actualEntryIds ?? []).ToHashSet(StringComparer.Ordinal);
                var storedSet = storedIds.ToHashSet(StringComparer.Ordinal);
                if (!expectedSet.SetEquals(storedSet))
                {
                    bookingLedgerIssues++;
                    issues.Add(new MaintenanceIndexIssueDto(
                        "stale-booking-ledger-index", bid, null,
                        $"Booking ledger index has {storedSet.Count} entries but ledger has {expectedSet.Count}.",
                        Fixed: !dryRun));
                    if (!dryRun)
                    {
                        await _ledgerIndex.ReplaceAsync(bid, actualEntryIds ?? []);
                        fixedCount++;
                    }
                }
            }
        }

        // Check active bookings with ledger entries that are missing _ledger_index.json
        foreach (var (bid, actualEntryIds) in ledgerIdsByBooking.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!bookings.ContainsKey(bid) || actualEntryIds.Count == 0)
                continue;

            var storedIds = await _ledgerIndex.ReadIfPresentAsync(bid);
            if (storedIds is null)
            {
                bookingLedgerIssues++;
                issues.Add(new MaintenanceIndexIssueDto(
                    "missing-booking-ledger-index", bid, null,
                    $"Active booking '{bid}' has {actualEntryIds.Count} ledger entries but no _ledger_index.json.",
                    Fixed: !dryRun));
                if (!dryRun)
                {
                    await _ledgerIndex.ReplaceAsync(bid, actualEntryIds);
                    fixedCount++;
                }
            }
        }

        var reloaded = false;
        if (!dryRun)
        {
            await ReloadAllMemoryCachesAsync();
            reloaded = true;
        }

        return new MaintenanceIndexCacheReportDto(
            CollectionsChecked: collectionsChecked,
            MissingIndexEntriesFound: missingIndex,
            OrphanedIndexEntriesFound: orphanedIndex,
            StaleCollectionCachesFound: staleCaches,
            BookingLedgerIndexIssuesFound: bookingLedgerIssues,
            IssuesFixed: fixedCount,
            MemoryCachesReloaded: reloaded,
            Issues: issues.Take(200).ToList());
    }

    private async Task ReloadAllMemoryCachesAsync()
    {
        if (_store is ICacheReload storeReload)
            await storeReload.ReloadAsync();
        if (_ledger is ICacheReload ledgerReload)
            await ledgerReload.ReloadAsync();
        _listCache?.Clear();
        _openDue?.Clear();
        if (_endpointCache is not null)
        {
            foreach (var tag in EndpointCacheTags)
                _endpointCache.InvalidateTag(tag);
        }
    }

    // ─── Storage Helpers ────────────────────────────────────────────────────

    private async Task<Dictionary<string, T>> ReadCollectionAsync<T>(string collection) where T : class
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        var index = await _store.GetIndexAsync(collection);
        foreach (var id in index.Values.Distinct(StringComparer.Ordinal))
        {
            var item = await _store.GetAsync<T>(collection, id);
            if (item is not null)
                result[id] = item;
        }
        return result;
    }

    private async Task SaveCheckpointAsync(MaintenanceCheckpointStorage checkpoint)
    {
        await _store.PutAsync(CheckpointsCollection, checkpoint.ResumeToken, checkpoint);
    }

    private async Task PersistRunHistoryAsync(MaintenanceRunResultDto result)
    {
        var item = new MaintenanceRunHistoryItemDto(
            RunId: result.RunId,
            DryRun: result.DryRun,
            Trigger: result.Trigger,
            TriggeredBy: result.TriggeredBy,
            StartedUtc: result.StartedUtc,
            CompletedUtc: result.CompletedUtc,
            DurationMs: result.DurationMs,
            AsOfDate: result.AsOfDate,
            RetentionYears: result.RetentionYears,
            CutoffDate: result.CutoffDate,
            ChainsProcessed: result.ChainsProcessedInBatch,
            RemainingChains: result.RemainingChains,
            Completed: result.Completed,
            ResumeToken: result.ResumeToken,
            ExpiredBookingsRemoved: result.ExpiredBookingsRemoved,
            ExpiredCancelledBookingsRemoved: result.ExpiredCancelledBookingsRemoved,
            ExpiredPosSalesRemoved: result.ExpiredPosSalesRemoved,
            RelatedRecordsRemoved: result.RelatedRecordsRemoved,
            LedgerEntriesRemoved: result.LedgerEntriesRemoved,
            CarryForwardEntriesWritten: result.CarryForwardEntriesWritten,
            GuestsRemoved: result.GuestsRemoved,
            BlockedCount: result.BlockedCount,
            IndexAndCacheIssuesFound: result.IndexAndCacheReport.MissingIndexEntriesFound
                + result.IndexAndCacheReport.OrphanedIndexEntriesFound
                + result.IndexAndCacheReport.StaleCollectionCachesFound
                + result.IndexAndCacheReport.BookingLedgerIndexIssuesFound,
            IndexAndCacheIssuesFixed: result.IndexAndCacheReport.IssuesFixed) with { IntegrationEvents = result.IntegrationEvents };

        var id = $"{result.RunId}_{Guid.NewGuid():N}"[..40];
        await _store.PutAsync(RunsCollection, id, item);
        if (_events is not null)
        {
            await _events.PublishAsync(
                IntegrationEventTypes.MaintenanceCompleted,
                "hoteldruid.maintenance",
                entityType: "maintenance_run",
                entityId: result.RunId,
                payload: new Dictionary<string, object?>
                {
                    ["runId"] = result.RunId,
                    ["dryRun"] = result.DryRun,
                    ["trigger"] = result.Trigger,
                    ["completed"] = result.Completed,
                    ["expiredBookingsRemoved"] = result.ExpiredBookingsRemoved,
                    ["guestsRemoved"] = result.GuestsRemoved,
                    ["carryForwardEntriesWritten"] = result.CarryForwardEntriesWritten,
                    ["blockedCount"] = result.BlockedCount
                },
                actor: result.TriggeredBy);
        }
    }

    private static List<string> EnumerateCollectionDocumentFiles(string collectionDir)
    {
        var files = new List<string>();
        foreach (var file in Directory.EnumerateFiles(collectionDir, "*.json", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (StoreLayout.IsCollectionMetaFile(name))
                continue;
            files.Add(file);
        }
        return files;
    }

    private Dictionary<string, string> ReadIndexDictionary(string collectionName, string indexPath)
    {
        if (!File.Exists(indexPath))
            return new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var raw = File.ReadAllText(indexPath);
            if (_secure is not null)
                raw = _secure.ReadStoredText(collectionName, raw);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(raw, Json)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private void WriteIndexDictionary(string collectionName, string indexPath, Dictionary<string, string> index)
    {
        var json = JsonSerializer.Serialize(index, Json);
        if (_secure is not null)
            json = _secure.WriteStoredText(collectionName, json);
        var temp = indexPath + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, indexPath, overwrite: true);
    }

    private bool IsCollectionCacheFresh(string collectionName, string cachePath, List<string> actualFiles)
    {
        try
        {
            var raw = File.ReadAllText(cachePath);
            if (_secure is not null)
                raw = _secure.ReadStoredText(collectionName, raw);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (!root.TryGetProperty("version", out var v) || v.GetInt32() != 2)
                return false;
            if (!root.TryGetProperty("entryCount", out var cnt) || cnt.GetInt32() != actualFiles.Count)
                return false;
            if (!root.TryGetProperty("files", out var filesEl) || filesEl.ValueKind != JsonValueKind.Object)
                return false;

            var count = 0;
            foreach (var prop in filesEl.EnumerateObject())
                count++;
            if (count != actualFiles.Count)
                return false;

            foreach (var file in actualFiles)
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (string.IsNullOrWhiteSpace(id) || !filesEl.TryGetProperty(id, out var stamp))
                    return false;
                var info = new FileInfo(file);
                if (!stamp.TryGetProperty("length", out var len) || len.GetInt64() != info.Length)
                    return false;
                if (!stamp.TryGetProperty("writeTicks", out var ticks) || ticks.GetInt64() != info.LastWriteTimeUtc.Ticks)
                    return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static DateOnly? MaxDate(params DateOnly?[] dates)
    {
        DateOnly? max = null;
        foreach (var d in dates)
            if (d.HasValue && (!max.HasValue || d.Value > max.Value))
                max = d.Value;
        return max;
    }

    private static string BuildBookingSummary(string primaryId, BookingStorageModel b, int memberCount)
    {
        var groupTag = memberCount > 1 ? $" (group of {memberCount} bookings)" : "";
        return $"Booking {primaryId}{groupTag} ({b.ArrivalDate:yyyy-MM-dd}..{b.DepartureDate:yyyy-MM-dd})";
    }

    private static MaintenanceIndexCacheReportDto EmptyIndexReport()
        => new(0, 0, 0, 0, 0, 0, false, []);

    // ─── Internal Types ─────────────────────────────────────────────────────

    private sealed record ChainPlan(
        string Key,
        string Kind,
        string PrimaryId,
        string Summary,
        DateOnly LastActivityDate,
        List<string> BookingIds,
        List<(string Collection, string Id)> RecordsToDelete,
        List<LedgerEntry> LedgerEntries)
    {
        public int RelatedRecordCount => RecordsToDelete.Count;
    }

    private sealed record CarryForwardLine(
        string AccountCode,
        string AccountGroup,
        string? DebtorId,
        decimal Debit,
        decimal Credit);

    private sealed record MaintenancePlan(
        int TotalChainsEvaluated,
        List<ChainPlan> ExpiredChains,
        List<MaintenanceBlockedItemDto> BlockedItems,
        List<MaintenanceGuestCandidateDto> GuestsToRemove,
        int GuestsKeptCount,
        List<LedgerEntry> ExistingCarryForwardEntries)
    {
        public Dictionary<string, HashSet<string>> AllChainReferences { get; init; } = new(StringComparer.Ordinal);
    }

    private sealed class PolicyOverrideRef
    {
        public string? BookingId { get; set; }
    }

    public sealed class MaintenanceCheckpointStorage
    {
        public string ResumeToken { get; set; } = "";
        public string RunId { get; set; } = "";
        public DateOnly AsOfDate { get; set; }
        public int RetentionYears { get; set; }
        public DateOnly CutoffDate { get; set; }
        public int TotalChainsPlanned { get; set; }
        public int ChainsProcessed { get; set; }
        public List<string> RemainingChainKeys { get; set; } = [];
        public List<string>? RemainingEventKeys { get; set; }
        public bool Completed { get; set; }
        public DateTime CreatedUtc { get; set; }
        public DateTime UpdatedUtc { get; set; }
    }
}
