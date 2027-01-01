using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Api.Tests.Services;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed partial class DataMaintenanceApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private sealed class MutableBillingClock(DateTime start) : IBillingClock
    {
        public DateTime UtcNow { get; set; } = start;
    }

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private MutableBillingClock _clock = null!;
    private string _root = null!;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_factory is not null)
            await BillingInvariants.AssertAsync(_factory.Services);
        _client?.Dispose();
        _factory?.Dispose();
        if (!string.IsNullOrWhiteSpace(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ElevenYearRetentionCleanup_keeps_repeat_guests_purges_expired_chains_blocks_open_items_and_preserves_trial_balance()
    {
        // Clock is 2027-01-01; default retention is 10 years -> cutoff is 2017-01-01.
        await StartAsync(new DateTime(2027, 1, 1, 8, 0, 0, DateTimeKind.Utc));

        var store = _factory.Services.GetRequiredService<IKeyValueStore>();
        var ledger = _factory.Services.GetRequiredService<ILedgerRepository>();
        var chart = await _factory.Services.GetRequiredService<IAccountChart>().CurrentAsync();

        var room = await PostAsync<IdName>("/api/rooms", new { Name = "M-101", Capacity = 2 });

        // 3 repeat guests: have settled stays & POS sales in 2015-2016 (expired) AND stays in 2022-2025 (recent)
        var repeatGuestIds = new List<string>();
        var repeatExpiredBookingIds = new List<string>();
        var repeatRecentBookingIds = new List<string>();
        var repeatExpiredPosIds = new List<string>();
        var repeatRecentPosIds = new List<string>();

        for (var i = 0; i < 3; i++)
        {
            var g = await PostAsync<IdName>("/api/clients", new { FirstName = $"Repeat{i}", LastName = "Guest", Email = $"repeat{i}@example.test" });
            repeatGuestIds.Add(g.Id);

            // Old settled stay in 2015 + 2016 (>10 years old)
            foreach (var oldYear in new[] { 2015, 2016 })
            {
                var bid = await SeedSettledBookingChainAsync(store, ledger, chart, g.Id, room.Id, oldYear, month: 6 + i, amount: 200m + i * 25m);
                repeatExpiredBookingIds.Add(bid);
            }

            // Old settled POS sale in 2015
            var oldPosId = await SeedSettledPosSaleAsync(store, ledger, chart, g.Id, 2015, month: 8, amount: 35m + i * 5m);
            repeatExpiredPosIds.Add(oldPosId);

            // Recent stays across 2020-2025 (within 10 years)
            foreach (var recentYear in new[] { 2020, 2023, 2025 })
            {
                var bid = await SeedSettledBookingChainAsync(store, ledger, chart, g.Id, room.Id, recentYear, month: 5 + i, amount: 250m + i * 20m);
                repeatRecentBookingIds.Add(bid);
            }

            // Recent POS sale in 2025
            var recentPosId = await SeedSettledPosSaleAsync(store, ledger, chart, g.Id, 2025, month: 9, amount: 45m);
            repeatRecentPosIds.Add(recentPosId);
        }

        // 3 one-time old guests: only have settled stays/POS in 2015-2016 -> should be removed completely
        var oneTimeOldGuestIds = new List<string>();
        var oneTimeOldBookingIds = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var g = await PostAsync<IdName>("/api/clients", new { FirstName = $"OneTime{i}", LastName = "Old", Email = $"old{i}@example.test" });
            oneTimeOldGuestIds.Add(g.Id);
            var bid = await SeedSettledBookingChainAsync(store, ledger, chart, g.Id, room.Id, 2015 + (i % 2), month: 4, amount: 180m);
            oneTimeOldBookingIds.Add(bid);
        }

        // 1 old guest with an UNPAID open invoice from 2015 -> MUST be blocked and kept
        var blockedGuest = await PostAsync<IdName>("/api/clients", new { FirstName = "Open", LastName = "Debtor", Email = "open@example.test" });
        var blockedBookingId = await SeedUnpaidOldBookingChainAsync(store, ledger, chart, blockedGuest.Id, room.Id, 2015, amount: 320m);

        // 1 old guest with a 2015 stay whose payment/activity happened in 2020 (<10 years ago) -> MUST NOT expire
        var lateActivityGuest = await PostAsync<IdName>("/api/clients", new { FirstName = "Late", LastName = "Activity", Email = "late@example.test" });
        var lateActivityBookingId = await SeedSettledBookingChainAsync(store, ledger, chart, lateActivityGuest.Id, room.Id, 2015, month: 3, amount: 150m, paymentYearOverride: 2020);

        // Integration events: a recent event still goes away with the booking or sale it references.
        var removedChainEvents = new List<string>();
        var removedExpiredEvents = new List<string>();
        var keptEvents = new List<string>();
        var oldEventTime = new DateTime(2016, 6, 1, 10, 0, 0, DateTimeKind.Utc);
        var recentEventTime = new DateTime(2025, 6, 1, 10, 0, 0, DateTimeKind.Utc);
        var allLedgerBefore = await ledger.ReadAllAsync();

        foreach (var bid in repeatExpiredBookingIds.Concat(oneTimeOldBookingIds))
        {
            var id = "evt_booking_" + bid;
            await SeedEventAsync(store, id, recentEventTime, "booking", bid, new { bookingId = bid });
            removedChainEvents.Add(id);
        }
        foreach (var pid in repeatExpiredPosIds)
        {
            var id = "evt_sale_" + pid;
            await SeedEventAsync(store, id, recentEventTime, payload: new { details = new { saleId = pid } });
            removedChainEvents.Add(id);
        }
        var paymentJournal = allLedgerBefore.First(e => e.BookingId == repeatExpiredBookingIds[0] && e.EntryType == "payment").JournalId!;
        await SeedEventAsync(store, "evt_old_payment", oldEventTime, "payment", paymentJournal, new { journalId = paymentJournal });
        removedChainEvents.Add("evt_old_payment");

        await SeedEventAsync(store, "evt_expired_guest", oldEventTime, "client", repeatGuestIds[0], new { clientId = repeatGuestIds[0] });
        removedExpiredEvents.Add("evt_expired_guest");
        await SeedEventAsync(store, "evt_expired_standalone", new DateTime(2016, 12, 31, 23, 59, 59, DateTimeKind.Utc));
        removedExpiredEvents.Add("evt_expired_standalone");
        // Events of blocked or not-yet-expired chains remain as long as those chains remain.
        await SeedEventAsync(store, "evt_old_blocked", oldEventTime, "booking", blockedBookingId);
        keptEvents.Add("evt_old_blocked");
        await SeedEventAsync(store, "evt_old_late_activity", oldEventTime, "booking", lateActivityBookingId);
        keptEvents.Add("evt_old_late_activity");

        foreach (var bid in repeatRecentBookingIds.Concat(new[] { blockedBookingId, lateActivityBookingId }))
        {
            var id = "evt_kept_" + bid;
            await SeedEventAsync(store, id, recentEventTime, "booking", bid, new { bookingId = bid });
            keptEvents.Add(id);
        }
        foreach (var pid in repeatRecentPosIds)
        {
            var id = "evt_kept_" + pid;
            await SeedEventAsync(store, id, recentEventTime, "pos_sale", pid);
            keptEvents.Add(id);
        }
        // The repeat guest remains; an event about the guest alone is not part of an expired booking chain.
        await SeedEventAsync(store, "evt_kept_guest", recentEventTime, "client", repeatGuestIds[0], new { clientId = repeatGuestIds[0] });
        keptEvents.Add("evt_kept_guest");
        await SeedEventAsync(store, "evt_kept_boundary", new DateTime(2017, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        keptEvents.Add("evt_kept_boundary");

        var expectedEvents = new MaintenanceIntegrationEventsDto(
            ChainEvents: removedChainEvents.Count,
            ChainEventDeliveries: removedChainEvents.Count * 2,
            ExpiredEvents: removedExpiredEvents.Count,
            ExpiredEventDeliveries: removedExpiredEvents.Count * 2);
        Assert.Equal(13, expectedEvents.ChainEvents);

        // Reload caches so store/ledger see all seeded records cleanly
        if (store is ICacheReload sr) await sr.ReloadAsync();
        if (ledger is ICacheReload lr) await lr.ReloadAsync();

        // Capture full trial balance before cleanup (by AccountCode AND by AccountCode+DebtorId)
        var trialBefore = await ComputeTrialBalanceAsync(ledger);
        var debtorTrialBefore = await ComputeDebtorTrialBalanceAsync(ledger);

        // 1. Preview
        var preview = await _client.GetFromJsonAsync<MaintenancePreviewDto>("/api/maintenance/preview", Json);
        Assert.NotNull(preview);
        Assert.Equal(new DateOnly(2027, 1, 1), preview.AsOfDate);
        Assert.Equal(10, preview.RetentionYears);
        Assert.Equal(new DateOnly(2017, 1, 1), preview.CutoffDate);
        Assert.Equal(repeatExpiredBookingIds.Count + oneTimeOldBookingIds.Count, preview.ExpiredBookingChains); // 6 + 3 = 9
        Assert.Equal(repeatExpiredPosIds.Count, preview.ExpiredPosSaleChains); // 3
        Assert.Equal(1, preview.BlockedCount);
        Assert.Contains(preview.BlockedItems, b => b.ChainId == blockedBookingId && b.Reason == "unpaid-open-item");
        Assert.Equal(oneTimeOldGuestIds.Count, preview.GuestsToRemoveCount); // 3
        Assert.Equal(repeatGuestIds.Count + 2, preview.GuestsKeptCount); // 3 repeat + blocked + lateActivity = 5
        Assert.Contains(2015, preview.PurgedFiscalYears);
        Assert.Contains(2016, preview.PurgedFiscalYears);
        Assert.Equal(expectedEvents, preview.IntegrationEvents);

        var dryEvents = await PostAsync<MaintenanceRunResultDto>("/api/maintenance/run",
            new MaintenanceRunRequest(DryRun: true, BatchSize: 100, IncludeRetention: true, IncludeIndexAndCacheValidation: true));
        Assert.Equal(expectedEvents, dryEvents.IntegrationEvents);
        foreach (var id in removedChainEvents.Concat(removedExpiredEvents).Concat(keptEvents))
        {
            Assert.True(await store.ExistsAsync(IntegrationEventService.EventsCollection, id));
            Assert.True(await store.ExistsAsync(IntegrationEventService.DeliveriesCollection, id + "_d0"));
        }

        // 2. Execute live maintenance run
        var runResp = await _client.PostAsJsonAsync("/api/maintenance/run", new MaintenanceRunRequest(
            DryRun: false, BatchSize: 100, IncludeRetention: true, IncludeIndexAndCacheValidation: true));
        Assert.True(runResp.IsSuccessStatusCode, await runResp.Content.ReadAsStringAsync());
        var runResult = (await runResp.Content.ReadFromJsonAsync<MaintenanceRunResultDto>(Json))!;

        Assert.True(runResult.Completed);
        Assert.Null(runResult.ResumeToken);
        Assert.False(runResult.IdempotentNoOp);
        Assert.Equal(9, runResult.ExpiredBookingsRemoved);
        Assert.Equal(3, runResult.ExpiredPosSalesRemoved);
        Assert.Equal(3, runResult.GuestsRemoved);
        Assert.Equal(5, runResult.GuestsKept);
        Assert.Equal(1, runResult.BlockedCount);
        Assert.True(runResult.LedgerEntriesRemoved > 0);
        Assert.True(runResult.CarryForwardEntriesWritten > 0);
        Assert.Contains(2015, runResult.CarryForwardFiscalYears);
        Assert.Contains(2016, runResult.CarryForwardFiscalYears);
        Assert.True(runResult.IndexAndCacheReport.MemoryCachesReloaded);
        Assert.Equal(expectedEvents, runResult.IntegrationEvents);
        foreach (var id in removedChainEvents.Concat(removedExpiredEvents))
        {
            Assert.False(await store.ExistsAsync(IntegrationEventService.EventsCollection, id));
            Assert.False(await store.ExistsAsync(IntegrationEventService.DeliveriesCollection, id + "_d0"));
            Assert.False(await store.ExistsAsync(IntegrationEventService.DeliveriesCollection, id + "_d1"));
            Assert.DoesNotContain(id, (await store.GetIndexAsync(IntegrationEventService.EventsCollection)).Values);
        }
        foreach (var id in keptEvents)
        {
            Assert.True(await store.ExistsAsync(IntegrationEventService.EventsCollection, id));
            Assert.True(await store.ExistsAsync(IntegrationEventService.DeliveriesCollection, id + "_d0"));
            Assert.True(await store.ExistsAsync(IntegrationEventService.DeliveriesCollection, id + "_d1"));
        }

        // Verify repeat guests are ALL kept
        foreach (var gid in repeatGuestIds)
            Assert.NotNull(await store.GetAsync<ClientStorageModel>("clients", gid));

        // Verify one-time old guests are ALL removed
        foreach (var gid in oneTimeOldGuestIds)
            Assert.Null(await store.GetAsync<ClientStorageModel>("clients", gid));

        // Verify all expired bookings & POS sales are removed
        foreach (var bid in repeatExpiredBookingIds.Concat(oneTimeOldBookingIds))
            Assert.Null(await store.GetAsync<BookingStorageModel>("bookings", bid));
        foreach (var pid in repeatExpiredPosIds)
            Assert.Null(await store.GetAsync<PosSaleStorageModel>("pos_sales", pid));

        // Verify all recent bookings & POS sales are kept
        foreach (var bid in repeatRecentBookingIds)
            Assert.NotNull(await store.GetAsync<BookingStorageModel>("bookings", bid));
        foreach (var pid in repeatRecentPosIds)
            Assert.NotNull(await store.GetAsync<PosSaleStorageModel>("pos_sales", pid));

        // Verify blocked unpaid booking & its guest are kept
        Assert.NotNull(await store.GetAsync<BookingStorageModel>("bookings", blockedBookingId));
        Assert.NotNull(await store.GetAsync<ClientStorageModel>("clients", blockedGuest.Id));

        // Verify late-activity 2015 booking (paid in 2020) & its guest are kept
        Assert.NotNull(await store.GetAsync<BookingStorageModel>("bookings", lateActivityBookingId));
        Assert.NotNull(await store.GetAsync<ClientStorageModel>("clients", lateActivityGuest.Id));

        // Verify trial balance is 100% identical before & after via carried-forward opening balances!
        var trialAfter = await ComputeTrialBalanceAsync(ledger);
        var debtorTrialAfter = await ComputeDebtorTrialBalanceAsync(ledger);
        AssertTrialBalanceEqual(trialBefore, trialAfter);
        AssertDebtorTrialBalanceEqual(debtorTrialBefore, debtorTrialAfter);

        // Verify BillingInvariants pass
        await BillingInvariants.AssertAsync(_factory.Services);

        // 3. Second run is an idempotent no-op
        var secondResp = await _client.PostAsJsonAsync("/api/maintenance/run", new MaintenanceRunRequest(
            DryRun: false, BatchSize: 100, IncludeRetention: true, IncludeIndexAndCacheValidation: true));
        Assert.True(secondResp.IsSuccessStatusCode);
        var secondResult = (await secondResp.Content.ReadFromJsonAsync<MaintenanceRunResultDto>(Json))!;
        Assert.True(secondResult.Completed);
        Assert.True(secondResult.IdempotentNoOp);
        Assert.Equal(0, secondResult.ExpiredBookingsRemoved);
        Assert.Equal(0, secondResult.ExpiredPosSalesRemoved);
        Assert.Equal(0, secondResult.GuestsRemoved);
        Assert.Equal(0, secondResult.LedgerEntriesRemoved);
        Assert.Equal(new MaintenanceIntegrationEventsDto(), secondResult.IntegrationEvents);

        // Verify run history was persisted
        var history = await _client.GetFromJsonAsync<List<MaintenanceRunHistoryItemDto>>("/api/maintenance/runs", Json);
        Assert.NotNull(history);
        Assert.True(history.Count >= 2);
        Assert.Equal(expectedEvents, Assert.Single(history, h => h.RunId == dryEvents.RunId).IntegrationEvents);
        Assert.Equal(expectedEvents, Assert.Single(history, h => h.RunId == runResult.RunId).IntegrationEvents);
    }

    [Fact]
    public async Task BatchedRun_persists_checkpoint_and_resumes_cleanly_after_interruption()
    {
        await StartAsync(new DateTime(2027, 1, 1, 8, 0, 0, DateTimeKind.Utc));
        var store = _factory.Services.GetRequiredService<IKeyValueStore>();
        var ledger = _factory.Services.GetRequiredService<ILedgerRepository>();
        var chart = await _factory.Services.GetRequiredService<IAccountChart>().CurrentAsync();
        var room = await PostAsync<IdName>("/api/rooms", new { Name = "B-201", Capacity = 2 });

        var oldGuests = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var g = await PostAsync<IdName>("/api/clients", new { FirstName = $"Batch{i}", LastName = "Guest" });
            oldGuests.Add(g.Id);
            await SeedSettledBookingChainAsync(store, ledger, chart, g.Id, room.Id, 2015, month: 2 + i, amount: 120m + i * 10m);
        }

        var recentGuest = await PostAsync<IdName>("/api/clients", new { FirstName = "Active", LastName = "Guest" });
        await SeedSettledBookingChainAsync(store, ledger, chart, recentGuest.Id, room.Id, 2025, month: 6, amount: 300m);

        if (store is ICacheReload sr) await sr.ReloadAsync();
        if (ledger is ICacheReload lr) await lr.ReloadAsync();

        var trialBefore = await ComputeTrialBalanceAsync(ledger);

        // Batch 1 (2 of 5)
        var b1 = await PostAsync<MaintenanceRunResultDto>("/api/maintenance/run", new MaintenanceRunRequest(DryRun: false, BatchSize: 2));
        Assert.False(b1.Completed);
        Assert.Equal(2, b1.ChainsProcessedInBatch);
        Assert.Equal(2, b1.TotalChainsProcessed);
        Assert.Equal(3, b1.RemainingChains);
        Assert.False(string.IsNullOrWhiteSpace(b1.ResumeToken));

        var checkpoints = await _client.GetFromJsonAsync<List<MaintenanceCheckpointDto>>("/api/maintenance/checkpoints", Json);
        Assert.NotNull(checkpoints);
        Assert.Contains(checkpoints, c => c.ResumeToken == b1.ResumeToken && !c.Completed && c.RemainingChains == 3);

        // Batch 2 (2 more -> 4 of 5)
        var b2 = await PostAsync<MaintenanceRunResultDto>("/api/maintenance/run", new MaintenanceRunRequest(DryRun: false, BatchSize: 2, ResumeToken: b1.ResumeToken));
        Assert.False(b2.Completed);
        Assert.Equal(2, b2.ChainsProcessedInBatch);
        Assert.Equal(4, b2.TotalChainsProcessed);
        Assert.Equal(1, b2.RemainingChains);
        Assert.Equal(b1.ResumeToken, b2.ResumeToken);

        // Batch 3 (final 1 -> 5 of 5, guests cleaned up, indexes validated)
        var b3 = await PostAsync<MaintenanceRunResultDto>("/api/maintenance/run", new MaintenanceRunRequest(DryRun: false, BatchSize: 2, ResumeToken: b1.ResumeToken));
        Assert.True(b3.Completed);
        Assert.Equal(1, b3.ChainsProcessedInBatch);
        Assert.Equal(5, b3.TotalChainsProcessed);
        Assert.Equal(0, b3.RemainingChains);
        Assert.Null(b3.ResumeToken);
        Assert.Equal(5, b3.GuestsRemoved);
        Assert.Equal(1, b3.GuestsKept);

        // Re-running with completed resume token is a safe no-op
        var replay = await PostAsync<MaintenanceRunResultDto>("/api/maintenance/run", new MaintenanceRunRequest(DryRun: false, BatchSize: 2, ResumeToken: b1.ResumeToken));
        Assert.True(replay.Completed);
        Assert.True(replay.IdempotentNoOp);

        // Single consolidated cf-2015 journal & identical trial balance
        var allLedger = await ledger.ReadAllAsync();
        var cfJournals = allLedger.Where(e => e.EntryType == "retention_carry_forward").Select(e => e.JournalId).Distinct().ToList();
        Assert.Single(cfJournals, "cf-2015");
        AssertTrialBalanceEqual(trialBefore, await ComputeTrialBalanceAsync(ledger));
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task IndexAndCacheValidation_detects_and_repairs_orphaned_missing_and_stale_entries()
    {
        await StartAsync(new DateTime(2027, 1, 1, 8, 0, 0, DateTimeKind.Utc));
        await PostAsync<IdName>("/api/rooms", new { Name = "I-101", Capacity = 2 });
        await PostAsync<IdName>("/api/clients", new { FirstName = "Index", LastName = "Check" });

        // 1. Inject orphaned entry into clients/_index.json
        var clientsIdxPath = Path.Combine(_root, "collections", "clients", "_index.json");
        var clientsIdx = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(clientsIdxPath))!;
        clientsIdx["ghost-client-key"] = "nonexistent-client-id";
        await File.WriteAllTextAsync(clientsIdxPath, JsonSerializer.Serialize(clientsIdx));

        // 2. Inject missing index entry (document file on disk not in rooms/_index.json)
        var unindexedRoomId = "unindexedroom001";
        var unindexedRoomPath = Path.Combine(_root, "collections", "rooms", unindexedRoomId + ".json");
        await File.WriteAllTextAsync(unindexedRoomPath, "{\"name\":\"GhostRoom\",\"capacity\":2}");

        // 3. Inject corrupt/stale _cache.json in clients
        var staleCachePath = Path.Combine(_root, "collections", "clients", "_cache.json");
        await File.WriteAllTextAsync(staleCachePath, "{\"version\":1,\"corrupt\":true}");

        // 4. Inject orphaned booking ledger index directory
        var ghostBookingDir = Path.Combine(_root, "bookings", "ghost-booking-999");
        Directory.CreateDirectory(ghostBookingDir);
        await File.WriteAllTextAsync(Path.Combine(ghostBookingDir, "_ledger_index.json"), "[\"ledger_20150101_001\"]");

        // Detect only (repair=false)
        var dryResp = await _client.PostAsync("/api/maintenance/indexes/validate?repair=false", null);
        Assert.True(dryResp.IsSuccessStatusCode);
        var dryReport = (await dryResp.Content.ReadFromJsonAsync<MaintenanceIndexCacheReportDto>(Json))!;
        Assert.True(dryReport.OrphanedIndexEntriesFound >= 1);
        Assert.True(dryReport.MissingIndexEntriesFound >= 1);
        Assert.True(dryReport.StaleCollectionCachesFound >= 1);
        Assert.True(dryReport.BookingLedgerIndexIssuesFound >= 1);
        Assert.Equal(0, dryReport.IssuesFixed);
        Assert.False(dryReport.MemoryCachesReloaded);

        // Repair (repair=true)
        var fixResp = await _client.PostAsync("/api/maintenance/indexes/validate?repair=true", null);
        Assert.True(fixResp.IsSuccessStatusCode);
        var fixReport = (await fixResp.Content.ReadFromJsonAsync<MaintenanceIndexCacheReportDto>(Json))!;
        Assert.True(fixReport.IssuesFixed >= 4);
        Assert.True(fixReport.MemoryCachesReloaded);
        Assert.False(Directory.Exists(ghostBookingDir));

        // Verify clean after repair
        var afterResp = await _client.PostAsync("/api/maintenance/indexes/validate?repair=false", null);
        Assert.True(afterResp.IsSuccessStatusCode);
        var afterReport = (await afterResp.Content.ReadFromJsonAsync<MaintenanceIndexCacheReportDto>(Json))!;
        Assert.Equal(0, afterReport.OrphanedIndexEntriesFound);
        Assert.Equal(0, afterReport.MissingIndexEntriesFound);
        Assert.Equal(0, afterReport.StaleCollectionCachesFound);
        Assert.Equal(0, afterReport.BookingLedgerIndexIssuesFound);
    }

    [Fact]
    public void DeskAccess_gates_maintenance_routes_and_page_to_administrators_only()
    {
        foreach (var role in new[] { DeskAccess.Clerk, DeskAccess.RoomService, DeskAccess.Reports, DeskAccess.Messages })
        {
            Assert.False(DeskAccess.Allows("/api/maintenance/preview", "GET", [role]));
            Assert.False(DeskAccess.Allows("/api/maintenance/run", "POST", [role]));
            Assert.False(DeskAccess.AllowsPage("/maintenance", [role]));
        }

        Assert.True(DeskAccess.Allows("/api/maintenance/preview", "GET", [DeskAccess.Administrator]));
        Assert.True(DeskAccess.Allows("/api/maintenance/run", "POST", [DeskAccess.Administrator]));
        Assert.True(DeskAccess.AllowsPage("/maintenance", [DeskAccess.Administrator]));
    }

    // ─── Seeding & Trial Balance Helpers ────────────────────────────────────

    private async Task StartAsync(DateTime startUtc)
    {
        _root = Path.Combine(Path.GetTempPath(), "api-maint-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _clock = new MutableBillingClock(startUtc);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataRoot", _root);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBillingClock>();
                services.AddSingleton<IBillingClock>(_clock);
            });
        });
        _client = _factory.CreateClient();
        var save = await _client.PutAsJsonAsync("/api/system/configuration", new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            DefaultYear = startUtc.Year,
            TimeZoneId = "UTC",
            Privacy = new PrivacySettingsDto
            {
                InvoiceRetentionYears = 10,
                AccountingRetentionYears = 10,
                DunningRetentionYears = 10
            }
        });
        Assert.True(save.IsSuccessStatusCode, await save.Content.ReadAsStringAsync());
    }

    private static async Task<string> SeedSettledBookingChainAsync(
        IKeyValueStore store, ILedgerRepository ledger, AccountChart chart,
        string clientId, string roomId, int year, int month, decimal amount, int? paymentYearOverride = null)
    {
        var arrival = new DateOnly(year, month, 1);
        var departure = new DateOnly(year, month, 4);
        var payYear = paymentYearOverride ?? year;
        var issuedUtc = new DateTime(year, month, 4, 12, 0, 0, DateTimeKind.Utc);
        var paidUtc = new DateTime(payYear, month, 4, 14, 0, 0, DateTimeKind.Utc);

        var bookingId = $"bk_{year}_{Guid.NewGuid():N}"[..24];
        await store.PutAsync("bookings", bookingId, new BookingStorageModel
        {
            Year = year,
            ClientId = clientId,
            RoomId = roomId,
            ArrivalDate = arrival,
            DepartureDate = departure,
            Status = "CheckedOut",
            SettlementDate = paidUtc,
            EntryTime = issuedUtc
        });

        await store.PutAsync("booking_guests", $"bg_{bookingId}", new BookingGuestStorageModel
        {
            Year = year,
            BookingId = bookingId,
            ClientId = clientId,
            GuestNumber = 1,
            CardState = "filed"
        });

        var folioId = $"fol_{bookingId}";
        await store.PutAsync(BillingService.FolioCollection, folioId, new BillingFolioStorage
        {
            BookingId = bookingId,
            Year = year,
            Name = "Main",
            IsDefault = true,
            CreatedUtc = issuedUtc
        });

        var docId = $"inv_{bookingId}";
        var chargeId = $"chg_{bookingId}";
        await store.PutAsync(BillingService.ChargeCollection, chargeId, new BillingChargeStorage
        {
            FolioId = folioId,
            BookingId = bookingId,
            Year = year,
            ChargeKind = "Stay",
            Description = "Room stay",
            Quantity = 1,
            UnitAmount = amount,
            Net = amount,
            Tax = 0,
            Gross = amount,
            BaseNet = amount,
            BaseGross = amount,
            InvoicedDocumentId = docId,
            Allocations = [new BillingChargeAllocationStorage { DocumentId = docId, Line = 0, InvoicedGross = amount }]
        });

        await store.PutAsync(BillingService.DocumentCollection, docId, new BillingDocumentStorage
        {
            Type = BillingDocumentType.Invoice,
            State = BillingDocumentState.Issued,
            BookingId = bookingId,
            Year = year,
            FolioId = folioId,
            FiscalYear = year,
            Number = $"{year}-{bookingId[^6..]}",
            Currency = "EUR",
            BaseCurrency = "EUR",
            NetTotal = amount,
            GrossTotal = amount,
            BaseNetTotal = amount,
            BaseGrossTotal = amount,
            CreatedUtc = issuedUtc,
            IssuedUtc = issuedUtc,
            ArrivalDate = arrival,
            DepartureDate = departure,
            PaidAmount = amount,
            Lines = [new BillingLineStorage { Description = "Room stay", Quantity = 1, UnitAmount = amount, Net = amount, Gross = amount, ChargeId = chargeId }]
        });

        await store.PutAsync(BillingService.IssuedCollection, docId, new BillingIssuedSnapshotStorage
        {
            DocumentId = docId,
            Type = BillingDocumentType.Invoice,
            Number = $"{year}-{bookingId[^6..]}",
            BookingId = bookingId,
            Year = year,
            FolioId = folioId,
            FiscalYear = year,
            Currency = "EUR",
            BaseCurrency = "EUR",
            NetTotal = amount,
            GrossTotal = amount,
            BaseNetTotal = amount,
            BaseGrossTotal = amount,
            IssuedUtc = issuedUtc,
            ArrivalDate = arrival,
            DepartureDate = departure,
            Lines = [new BillingLineStorage { Description = "Room stay", Quantity = 1, UnitAmount = amount, Net = amount, Gross = amount, ChargeId = chargeId }]
        });

        // Balanced charge journal: DR GuestLedger / CR RoomRevenue
        var chargeJournal = $"j_chg_{bookingId}";
        await ledger.AppendEntryAsync(issuedUtc, new LedgerEntry
        {
            Timestamp = issuedUtc, EntryType = "checkin_charge", BookingId = bookingId, JournalId = chargeJournal,
            AccountCode = chart.GuestLedger, AccountGroup = "asset", Debit = amount, Credit = 0,
            SourceType = "billing-invoice", SourceId = docId, Status = "completed", IdempotencyKey = $"{chargeJournal}:dr"
        });
        await ledger.AppendEntryAsync(issuedUtc, new LedgerEntry
        {
            Timestamp = issuedUtc, EntryType = "checkin_charge", BookingId = bookingId, JournalId = chargeJournal,
            AccountCode = chart.RoomRevenue, AccountGroup = "revenue", Debit = 0, Credit = amount,
            SourceType = "billing-invoice", SourceId = docId, Status = "completed", IdempotencyKey = $"{chargeJournal}:cr"
        });

        // Balanced payment journal: DR Cash / CR GuestLedger (nets GuestLedger to 0!)
        var payJournal = $"j_pay_{bookingId}";
        await ledger.AppendEntryAsync(paidUtc, new LedgerEntry
        {
            Timestamp = paidUtc, EntryType = "payment", BookingId = bookingId, JournalId = payJournal,
            AccountCode = chart.Cash, AccountGroup = "asset", Debit = amount, Credit = 0,
            SourceType = "booking-payment", SourceId = docId, Status = "completed", IdempotencyKey = $"{payJournal}:dr"
        });
        await ledger.AppendEntryAsync(paidUtc, new LedgerEntry
        {
            Timestamp = paidUtc, EntryType = "payment", BookingId = bookingId, JournalId = payJournal,
            AccountCode = chart.GuestLedger, AccountGroup = "asset", Debit = 0, Credit = amount,
            SourceType = "booking-payment", SourceId = docId, Status = "completed", IdempotencyKey = $"{payJournal}:cr"
        });

        return bookingId;
    }

    private static async Task<string> SeedUnpaidOldBookingChainAsync(
        IKeyValueStore store, ILedgerRepository ledger, AccountChart chart,
        string clientId, string roomId, int year, decimal amount)
    {
        var arrival = new DateOnly(year, 7, 1);
        var departure = new DateOnly(year, 7, 3);
        var issuedUtc = new DateTime(year, 7, 3, 12, 0, 0, DateTimeKind.Utc);
        var bookingId = $"bk_open_{Guid.NewGuid():N}"[..24];
        var debtorId = $"dbt_{bookingId}";
        var docId = $"inv_{bookingId}";

        await store.PutAsync("bookings", bookingId, new BookingStorageModel
        {
            Year = year, ClientId = clientId, RoomId = roomId,
            ArrivalDate = arrival, DepartureDate = departure, Status = "CheckedOut", EntryTime = issuedUtc
        });
        await store.PutAsync(BillingService.DebtorCollection, debtorId, new BillingDebtorStorage
        {
            Kind = "company", Name = "Open Debtor Co", CreatedUtc = issuedUtc
        });
        await store.PutAsync(BillingService.OpenItemCollection, $"oi_{bookingId}", new BillingOpenItemStorage
        {
            InvoiceId = docId, DebtorId = debtorId, Number = $"{year}-OPEN",
            IssueDate = departure, DueDate = departure.AddDays(14),
            OriginalAmount = amount, OpenAmount = amount, BookingId = bookingId, Year = year, Currency = "EUR"
        });

        var jid = $"j_open_{bookingId}";
        await ledger.AppendEntryAsync(issuedUtc, new LedgerEntry
        {
            Timestamp = issuedUtc, EntryType = "checkin_charge", BookingId = bookingId, JournalId = jid,
            AccountCode = chart.AccountsReceivable, AccountGroup = "asset", Debit = amount, Credit = 0,
            DebtorId = debtorId, SourceType = "billing-invoice", SourceId = docId, Status = "completed", IdempotencyKey = $"{jid}:dr"
        });
        await ledger.AppendEntryAsync(issuedUtc, new LedgerEntry
        {
            Timestamp = issuedUtc, EntryType = "checkin_charge", BookingId = bookingId, JournalId = jid,
            AccountCode = chart.RoomRevenue, AccountGroup = "revenue", Debit = 0, Credit = amount,
            SourceType = "billing-invoice", SourceId = docId, Status = "completed", IdempotencyKey = $"{jid}:cr"
        });

        return bookingId;
    }

    private static async Task<string> SeedSettledPosSaleAsync(
        IKeyValueStore store, ILedgerRepository ledger, AccountChart chart,
        string clientId, int year, int month, decimal amount)
    {
        var saleDate = new DateOnly(year, month, 10);
        var ts = new DateTime(year, month, 10, 15, 0, 0, DateTimeKind.Utc);
        var saleId = $"pos_{year}_{Guid.NewGuid():N}"[..24];

        await store.PutAsync("pos_sales", saleId, new PosSaleStorageModel
        {
            Year = year, Date = saleDate, Description = "Bar & Coffee",
            Amount = (double)amount, Settlement = "paid", ClientId = clientId,
            PaymentMethod = "cash", Currency = "EUR"
        });

        var jid = $"j_pos_{saleId}";
        await ledger.AppendEntryAsync(ts, new LedgerEntry
        {
            Timestamp = ts, EntryType = "pos_sale", JournalId = jid,
            AccountCode = chart.Cash, AccountGroup = "asset", Debit = amount, Credit = 0,
            SourceType = "pos-sale", SourceId = saleId, Status = "completed", IdempotencyKey = $"{jid}:dr"
        });
        await ledger.AppendEntryAsync(ts, new LedgerEntry
        {
            Timestamp = ts, EntryType = "pos_sale", JournalId = jid,
            AccountCode = chart.RoomRevenue, AccountGroup = "revenue", Debit = 0, Credit = amount,
            SourceType = "pos-sale", SourceId = saleId, Status = "completed", IdempotencyKey = $"{jid}:cr"
        });

        return saleId;
    }

    private static async Task<Dictionary<string, decimal>> ComputeTrialBalanceAsync(ILedgerRepository ledger)
    {
        var lines = await ledger.ReadAllAsync();
        return lines
            .GroupBy(e => e.AccountCode ?? "", StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Math.Round(g.Sum(e => e.Debit - e.Credit), 2), StringComparer.Ordinal)
            .Where(kv => Math.Abs(kv.Value) >= 0.01m)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }

    private static async Task<Dictionary<string, decimal>> ComputeDebtorTrialBalanceAsync(ILedgerRepository ledger)
    {
        var lines = await ledger.ReadAllAsync();
        return lines
            .Where(e => !string.IsNullOrWhiteSpace(e.DebtorId))
            .GroupBy(e => $"{e.AccountCode}|{e.DebtorId}", StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Math.Round(g.Sum(e => e.Debit - e.Credit), 2), StringComparer.Ordinal)
            .Where(kv => Math.Abs(kv.Value) >= 0.01m)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }

    private static void AssertTrialBalanceEqual(Dictionary<string, decimal> expected, Dictionary<string, decimal> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (acct, bal) in expected)
        {
            Assert.True(actual.TryGetValue(acct, out var afterBal), $"Account {acct} missing from trial balance after maintenance.");
            Assert.Equal(bal, afterBal);
        }
    }

    private static void AssertDebtorTrialBalanceEqual(Dictionary<string, decimal> expected, Dictionary<string, decimal> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (key, bal) in expected)
        {
            Assert.True(actual.TryGetValue(key, out var afterBal), $"Debtor account {key} missing after maintenance.");
            Assert.Equal(bal, afterBal);
        }
    }

    private async Task<T> PostAsync<T>(string url, object body)
    {
        var resp = await _client.PostAsJsonAsync(url, body);
        Assert.True(resp.IsSuccessStatusCode, $"{url} -> {resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}");
        return (await resp.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private sealed record IdName(string Id, string? Name = null);
}
