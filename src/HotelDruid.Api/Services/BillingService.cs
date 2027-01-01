using System.Collections.Concurrent;
using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

public sealed partial class BillingService
{
    public const string PayerCollection = "billing_payers";
    public const string DocumentCollection = "billing_documents";
    public const string IssuedCollection = "billing_issued";

    private readonly IKeyValueStore _store;
    private readonly ISystemConfigurationStore _configStore;
    private readonly ILedgerRepository _ledger;
    private readonly IBookingLedgerIndexRepository _ledgerIndex;
    private readonly IFinancialPostingService _posting;
    private readonly IAccountChart _charts;
    private readonly BillingSequenceStore _sequences;
    private readonly IBillingClock _clock;
    private readonly IHttpContextAccessor? _http;
    private readonly BillingWriteAhead? _ahead;
    private readonly IReadOnlyList<IEInvoiceFormat> _einvoiceFormats;
    private readonly IEventPublisher? _events;
    private readonly SemaphoreSlim _recoverGate = new(1, 1);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _bookingMigrationGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _migrationStart = new();
    private Task? _migration;

    /// <summary>Test coordination. Called when a booking is about to migrate, before the per-booking lock.</summary>
    internal Func<string, Task>? MigrationEntered { get; set; }

    public BillingService(
        IKeyValueStore store,
        ISystemConfigurationStore configStore,
        ILedgerRepository ledger,
        IBookingLedgerIndexRepository ledgerIndex,
        IFinancialPostingService posting,
        IAccountChart charts,
        BillingSequenceStore sequences,
        IBillingClock clock,
        IHttpContextAccessor? http = null,
        BillingWriteAhead? ahead = null,
        IEnumerable<IEInvoiceFormat>? einvoiceFormats = null,
        IEventPublisher? events = null)
    {
        _store = store;
        _configStore = configStore;
        _ledger = ledger;
        _ledgerIndex = ledgerIndex;
        _posting = posting;
        _charts = charts;
        _sequences = sequences;
        _clock = clock;
        _http = http;
        _ahead = ahead;
        _einvoiceFormats = einvoiceFormats?.ToList() ?? [];
        _events = events;
    }

    public async Task RecoverWriteAheadAsync()
    {
        if (_ahead is null || BillingUnit.Current is not null)
            return;
        await _recoverGate.WaitAsync();
        try
        {
            if (_store is BillingStagingStore staging && _ledger is BillingStagingLedger ledger)
                await _ahead.RecoverUnitsAsync(staging, ledger);
            else
                await _ahead.RecoverAsync(_store);
        }
        finally
        {
            _recoverGate.Release();
        }
    }

    internal async Task<T> RunUnitAsync<T>(string propertyId, Func<Task<T>> action)
    {
        if (_ahead is null || BillingUnit.Current is not null || _store is not BillingStagingStore staging || _ledger is not BillingStagingLedger ledger)
            return await action();

        var unit = _ahead.BeginUnit(propertyId);
        try
        {
            var result = await action();
            await _ahead.CommitUnitAsync(unit, staging, ledger);
            return result;
        }
        catch (InvalidOperationException ex) when (ex.Message == "Billing write interrupted.")
        {
            _ahead.DetachUnit(unit);
            throw;
        }
        catch
        {
            await _ahead.RollbackUnitAsync(unit);
            throw;
        }
    }

    public async Task<BillingPayerDto> CreatePayerAsync(BillingPayerWriteDto request)
    {
        var error = BillingValidator.Payer(request);
        if (error is not null)
            throw new BillingException(error);

        var stored = await HydratePayerAsync(request);
        var name = PayerIndexName(stored);
        var id = await _store.CreateAsync(PayerCollection, name, stored);
        await EnsureDebtorForPayerAsync(id);
        return ToPayerDto(id, stored);
    }

    public async Task<BillingPayerDto?> GetPayerAsync(string id)
    {
        var stored = await _store.GetAsync<BillingPayerStorage>(PayerCollection, id);
        return stored is null ? null : ToPayerDto(id, stored);
    }

    public async Task<List<BillingPayerDto>> ListPayersAsync()
    {
        var rows = new List<BillingPayerDto>();
        foreach (var (name, id) in await _store.GetIndexAsync(PayerCollection))
        {
            var stored = await _store.GetAsync<BillingPayerStorage>(PayerCollection, id);
            if (stored is not null)
                rows.Add(ToPayerDto(id, stored));
            _ = name;
        }

        return rows.OrderBy(row => row.Name).ToList();
    }

    public async Task<BookingPartiesDto> GetBookingPartiesAsync(string bookingId, int year)
    {
        var booking = await LoadBookingAsync(bookingId, year);
        return BookingParties.Resolve(booking);
    }

    public async Task<BookingPartiesDto> SaveBookingPartiesAsync(string bookingId, int year, BookingPartiesDto request)
    {
        var booking = await LoadBookingAsync(bookingId, year);
        var parties = BookingParties.Normalize(request.Parties);
        foreach (var party in parties)
        {
            if (!string.IsNullOrWhiteSpace(party.ClientId)
                && await _store.GetAsync<ClientStorageModel>("clients", party.ClientId) is null)
                throw new BillingException("Client not found.", 404);
            if (!string.IsNullOrWhiteSpace(party.PayerId)
                && await _store.GetAsync<BillingPayerStorage>(PayerCollection, party.PayerId) is null)
                throw new BillingException("Payer not found.", 404);
        }

        booking.BillingParties = parties;
        var booker = parties.FirstOrDefault(party => string.Equals(party.Role, BookingPartyRole.Booker, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(booker?.ClientId))
            booking.BookerId = booker.ClientId;
        var payer = parties.FirstOrDefault(party => string.Equals(party.Role, BookingPartyRole.Payer, StringComparison.OrdinalIgnoreCase));
        booking.DefaultBillingPayerId = string.IsNullOrWhiteSpace(payer?.PayerId) ? null : payer.PayerId;
        await _store.UpdateAsync("bookings", bookingId, booking);
        await SyncDefaultFolioPayerAsync(bookingId, year, booking);
        return BookingParties.Resolve(booking);
    }

    public async Task LinkBookingPayersAsync(string bookingId, BookingBillingLinkDto link)
    {
        var booking = await _store.GetAsync<BookingStorageModel>("bookings", bookingId)
            ?? throw new BillingException("Booking not found.", 404);
        booking.BillingPayerIds = link.PayerIds?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        booking.DefaultBillingPayerId = string.IsNullOrWhiteSpace(link.DefaultPayerId) ? booking.DefaultBillingPayerId : link.DefaultPayerId;
        await _store.UpdateAsync("bookings", bookingId, booking);
    }

    public async Task<BillingDocumentDto> CreateDraftFromFolioAsync(BillingDraftRequest request)
    {
        var error = BillingValidator.Draft(request);
        if (error is not null)
            throw new BillingException(error);

        await RecoverWriteAheadAsync();
        var booking = await LoadBookingAsync(request.BookingId!, request.Year);
        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var currency = First(request.Currency, config.DefaultCurrency, config.Settings?.GetValueOrDefault("Currency"), "EUR")!;
        var baseCurrency = First(config.DefaultCurrency, config.Settings?.GetValueOrDefault("Currency"), "EUR")!;
        var rate = request.ExchangeRate is > 0 ? request.ExchangeRate.Value : 1m;
        await EnsureBookingFoliosAsync(request.BookingId!, request.Year);
        var folioId = await ResolveInvoiceFolioAsync(request.BookingId!, request.Year, request.FolioId);
        var folio = await _store.GetAsync<BillingFolioStorage>(FolioCollection, folioId)
            ?? throw new BillingException("Folio not found.", 404);

        var payer = await ResolveFolioPayerAsync(booking, First(request.PayerId, folio.PayerId));
        await _store.UpdateAsync("bookings", request.BookingId!, booking);
        var propertyId = await PropertyIdAsync(booking);
        var type = string.IsNullOrWhiteSpace(request.Type) ? BillingDocumentType.Invoice : request.Type.Trim();

        var document = new BillingDocumentStorage
        {
            Type = type,
            State = BillingDocumentState.Draft,
            BookingId = request.BookingId,
            Year = request.Year,
            FolioId = folioId,
            PropertyId = propertyId,
            FiscalYear = booking.Year > 0 ? booking.Year : _clock.UtcNow.Year,
            PayerId = payer.Id,
            PayerExplicit = !string.IsNullOrWhiteSpace(request.PayerId),
            RelatedDocumentId = Blank(request.RelatedDocumentId),
            RelationType = Blank(request.RelationType),
            Currency = currency,
            BaseCurrency = baseCurrency,
            ExchangeRate = rate,
            CurrencyDecimals = BillingMoney.Decimals(currency),
            CreatedUtc = _clock.UtcNow,
            Payer = payer.Snapshot,
            Seller = SellerFrom(config),
            PrepaidAmount = await FolioPrepaidAsync(request.BookingId!, booking, folioId),
            ArrivalDate = booking.ActualArrivalDate ?? booking.ArrivalDate,
            DepartureDate = booking.ActualDepartureDate ?? booking.DepartureDate,
            InvoiceRecipient = await ResolveRecipientAsync(booking, payer.Snapshot)
        };

        await FillFromFolioChargesAsync(document);
        await ApplyPrepaymentDeductionsAsync(document);
        AssertBillableDocument(document);
        var id = await _store.CreateAsync(DocumentCollection, DocumentIndexName(document), document);
        return await ToDocumentDtoAsync(id, document);
    }

    public async Task<List<BillingDocumentDto>> ListDocumentsAsync(string? bookingId = null, int? year = null)
    {
        var rows = new List<BillingDocumentDto>();
        foreach (var id in (await _store.GetIndexAsync(DocumentCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var stored = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id);
            if (stored is null)
                continue;
            if (!string.IsNullOrWhiteSpace(bookingId)
                && !string.Equals(stored.BookingId, bookingId, StringComparison.OrdinalIgnoreCase)
                && (stored.BookingIds is null || !stored.BookingIds.Contains(bookingId, StringComparer.OrdinalIgnoreCase)))
                continue;
            if (year is > 0 && stored.Year != year)
                continue;
            rows.Add(await ToDocumentDtoAsync(id, stored));
        }

        return rows.OrderByDescending(row => row.CreatedUtc).ToList();
    }

    public async Task<BillingDocumentDto?> GetDocumentAsync(string id)
    {
        var stored = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id);
        return stored is null ? null : await ToDocumentDtoAsync(id, stored);
    }

    public async Task<BillingDocumentDto> UpdateDraftAsync(string id, BillingDocumentStorage incoming)
    {
        var stored = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id)
            ?? throw new BillingException("Document not found.", 404);
        var frozen = BillingValidator.Edit(stored.State);
        if (frozen is not null)
            throw new BillingException(frozen, 409);

        if (!string.IsNullOrWhiteSpace(incoming.PayerId) && !string.Equals(incoming.PayerId, stored.PayerId, StringComparison.OrdinalIgnoreCase))
            stored.PayerExplicit = true;
        stored.PayerId = incoming.PayerId ?? stored.PayerId;
        stored.RelatedDocumentId = incoming.RelatedDocumentId ?? stored.RelatedDocumentId;
        stored.RelationType = incoming.RelationType ?? stored.RelationType;
        stored.Currency = incoming.Currency ?? stored.Currency;
        stored.ExchangeRate = incoming.ExchangeRate > 0 ? incoming.ExchangeRate : stored.ExchangeRate;
        if (incoming.Lines.Count > 0)
            stored.Lines = incoming.Lines;
        BillingTax.StampTotals(stored);
        await _store.UpdateAsync(DocumentCollection, id, stored);
        return await ToDocumentDtoAsync(id, stored);
    }

    public async Task RejectIssuedEditAsync(string id)
    {
        var stored = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id)
            ?? throw new BillingException("Document not found.", 404);
        var frozen = BillingValidator.Edit(stored.State);
        if (frozen is not null)
            throw new BillingException(frozen, 409);
    }

    public async Task<BillingDocumentDto> IssueAsync(string id, BillingIssueRequest? request)
    {
        await RecoverWriteAheadAsync();
        var stored = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id)
            ?? throw new BillingException("Document not found.", 404);

        var issueError = BillingValidator.Issue(stored.Type, stored.State);
        if (issueError is not null && !BillingDocumentState.IsIssuedFamily(stored.State))
            throw new BillingException(issueError, 409);

        var idempotency = First(request?.IdempotencyKey, stored.IdempotencyKey, id)!;
        if (BillingDocumentState.IsIssuedFamily(stored.State))
        {
            if (!string.IsNullOrWhiteSpace(stored.IdempotencyKey)
                && !string.Equals(stored.IdempotencyKey, idempotency, StringComparison.Ordinal))
                throw new BillingException("This document is already issued.", 409);
            await EnsurePostedAsync(id, stored);
            return await ToDocumentDtoAsync(id, stored);
        }

        var issueGate = IssueGate(stored.PropertyId ?? "hotel");
        await issueGate.WaitAsync();
        try
        {
            return await RunUnitAsync(stored.PropertyId ?? "hotel", () => IssueLockedAsync(id, stored, request, idempotency));
        }
        finally
        {
            issueGate.Release();
        }
    }

    private async Task<BillingDocumentDto> IssueLockedAsync(string id, BillingDocumentStorage stored, BillingIssueRequest? request, string idempotency)
    {
        stored = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id) ?? stored;
        if (BillingDocumentState.IsIssuedFamily(stored.State))
        {
            await EnsurePostedAsync(id, stored);
            return await ToDocumentDtoAsync(id, stored);
        }

        if (string.Equals(stored.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase))
        {
            await IssueCreditNoteAsync(id, stored, request);
            return await ToDocumentDtoAsync(id, stored);
        }

        if (IsPrepayment(stored.Type))
            return await IssuePrepaymentAsync(id, stored, request, idempotency);

        await EnsureMigratedAsync();
        await MigrateBookingAsync(stored.BookingId!, stored.Year);
        var booking = await LoadBookingAsync(stored.BookingId!, stored.Year);
        if (string.IsNullOrWhiteSpace(stored.GroupKey))
        {
            var folio = string.IsNullOrWhiteSpace(stored.FolioId)
                ? null
                : await _store.GetAsync<BillingFolioStorage>(FolioCollection, stored.FolioId);
            var folioPayer = await ResolveFolioPayerAsync(booking, stored.PayerExplicit ? stored.PayerId : folio?.PayerId);
            stored.PayerId = folioPayer.Id ?? stored.PayerId;
            stored.Payer = folioPayer.Snapshot;
            stored.InvoiceRecipient = await ResolveRecipientAsync(booking, stored.Payer);
            stored.PrepaidAmount = await FolioPrepaidAsync(stored.BookingId!, booking, stored.FolioId);
            stored.ArrivalDate = booking.ActualArrivalDate ?? booking.ArrivalDate;
            stored.DepartureDate = booking.ActualDepartureDate ?? booking.DepartureDate;
            stored.FolioId = await ResolveInvoiceFolioAsync(stored.BookingId!, stored.Year, stored.FolioId);
            await FillFromFolioChargesAsync(stored);
        }
        await ApplyPrepaymentDeductionsAsync(stored);
        AssertBillableDocument(stored);
        if (!string.IsNullOrWhiteSpace(stored.GroupKey))
            await AssertGroupInvoiceAllowedAsync(stored.GroupKey, await GroupMembersAsync(stored.GroupKey), id);

        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var reused = await ReusePrintedNumberAsync(booking, stored);
        string number;
        if (!string.IsNullOrWhiteSpace(reused))
        {
            number = reused;
            var sequence = BillingSequenceStore.ParseSequence(number);
            await _sequences.EnsureAtLeastAsync(stored.PropertyId ?? "hotel", stored.Type ?? BillingDocumentType.Invoice, stored.FiscalYear, sequence);
        }
        else
        {
            var allocated = await _sequences.AllocateAsync(
                stored.PropertyId ?? "hotel",
                stored.Type ?? BillingDocumentType.Invoice,
                stored.FiscalYear,
                config.BillingNumberPrefix,
                config.BillingNumberFormat);
            number = allocated.Number;
            if (string.Equals(stored.PropertyId, "hotel", StringComparison.OrdinalIgnoreCase)
                && string.Equals(stored.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase))
            {
                await InvoiceSeries.SyncConfigAsync(_configStore, config, stored.FiscalYear, allocated.Sequence, receipt: false);
            }
        }

        var clerk = First(request?.CreatedBy, RequestActor.KnownName(_http?.HttpContext), "billing");
        stored.Number = number;
        stored.State = BillingDocumentState.Issued;
        stored.IssuedUtc = _clock.UtcNow;
        stored.IssuedBy = clerk;
        stored.IdempotencyKey = idempotency;
        stored.Seller = SellerFrom(config);
        if (!string.IsNullOrWhiteSpace(stored.PayerId))
        {
            var payer = await _store.GetAsync<BillingPayerStorage>(PayerCollection, stored.PayerId);
            if (payer is not null)
                stored.Payer = Snapshot(payer);
        }

        await ApplyActiveAddOnLinesAsync(id, stored, config, clerk);
        await StampDebtorDueDateAsync(stored);

        var snapshot = ToSnapshot(id, stored);
        if (!await _store.ExistsAsync(IssuedCollection, id))
            await _store.PutAsync(IssuedCollection, id, snapshot, indexKey: id);
        await _store.UpdateAsync(DocumentCollection, id, stored);

        if (string.Equals(stored.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(booking.IssuedInvoiceNumber))
        {
            booking.IssuedInvoiceNumber = number;
            await _store.UpdateAsync("bookings", stored.BookingId!, booking);
        }

        await CommitPrepaymentDeductionsAsync(id, stored);
        await EnsurePostedAsync(id, stored);
        await AfterIssueAsync(id, stored);
        await MarkFolioChargesInvoicedAsync(id, stored);
        await ApplyDebtorIssueAsync(id, stored);
        await SettleIssuedDocumentAsync(id);
        var dto = await ToDocumentDtoAsync(id, stored);
        if (_events is not null)
        {
            await _events.PublishAsync(
                IntegrationEventTypes.InvoiceIssued,
                "hoteldruid.billing",
                entityType: "billing_document",
                entityId: id,
                payload: new Dictionary<string, object?>
                {
                    ["documentId"] = id,
                    ["documentNumber"] = dto.Number,
                    ["documentType"] = dto.Type,
                    ["bookingId"] = dto.BookingId,
                    ["grossTotal"] = dto.GrossTotal,
                    ["netTotal"] = dto.NetTotal,
                    ["taxTotal"] = dto.TaxTotal,
                    ["currency"] = dto.Currency
                },
                actor: request?.CreatedBy);
        }
        return dto;
    }

    public async Task<BillingIssuedSnapshotStorage?> GetIssuedSnapshotAsync(string id)
        => await _store.GetAsync<BillingIssuedSnapshotStorage>(IssuedCollection, id);

    public Task RunBackgroundMigrationAsync()
    {
        lock (_migrationStart)
        {
            _migration ??= MigrateAsync();
            return _migration;
        }
    }

    public Task EnsureMigratedAsync() => RunBackgroundMigrationAsync();

    public async Task MigrateAsync()
    {
        var config = await _configStore.GetAsync();
        if (config?.InvoiceSequence is not null)
        {
            foreach (var (key, last) in config.InvoiceSequence)
            {
                if (key.StartsWith("receipt-", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (int.TryParse(key, out var year))
                    await _sequences.EnsureAtLeastAsync("hotel", BillingDocumentType.Invoice, year, last);
            }
        }

        var scanned = 0;
        foreach (var (bookingId, booking) in await ScanBookingsAsync())
        {
            if (booking is null)
                continue;
            // Stays with no printed number are the common case. Read them from the
            // in-memory index and leave the desk free to save while this scan runs.
            if (!string.IsNullOrWhiteSpace(booking.IssuedInvoiceNumber) || !string.IsNullOrWhiteSpace(booking.PrintedInvoiceNumber))
                await MigrateBookingAsync(bookingId, booking.Year);
            if (++scanned % 32 == 0)
                await Task.Yield();
        }

        await SeedTariffPoliciesAsync();
        await RememberLedgerKeysAsync();
        await EnsureDebtorsForPayersAsync();
    }

    private async Task RememberLedgerKeysAsync()
    {
        var all = await _ledger.ReadAllAsync();
        foreach (var line in all)
        {
            if (string.IsNullOrWhiteSpace(line.SourceId))
                continue;
            var eventAmount = all.Where(item => item.JournalId == line.JournalId).Select(item => Math.Max(item.Debit, item.Credit)).DefaultIfEmpty(0).Max();
            var key = LedgerPostingKey.For(line.SourceType, line.SourceId, line.EntryType, line.BookingId, line.Notes, eventAmount);
            var id = LedgerPostingKey.StoreId(key);
            if (await _store.ExistsAsync(LedgerPostingKey.Collection, id))
                continue;
            await _store.PutAsync(LedgerPostingKey.Collection, id, new LedgerPostingKeyStorage
            {
                Key = key,
                JournalId = line.JournalId,
                PostedUtc = line.Timestamp
            }, indexKey: id);
        }
    }

    private async Task SeedTariffPoliciesAsync()
    {
        foreach (var id in (await _store.GetIndexAsync("tariffs")).Values.Distinct(StringComparer.Ordinal))
        {
            var tariff = await _store.GetAsync<TariffStorageModel>("tariffs", id);
            if (tariff is null || tariff.CancellationPolicy is not null)
                continue;
            tariff.CancellationPolicy = CancellationPolicyEvaluator.PropertyDefault();
            await _store.UpdateAsync("tariffs", id, tariff);
        }
    }

    private async Task<List<(string Id, BookingStorageModel? Booking)>> ScanBookingsAsync()
    {
        var rows = new List<(string Id, BookingStorageModel? Booking)>();
        if (_store is IIndexedReadStore indexed && indexed.Indexes("bookings"))
        {
            foreach (var row in await indexed.ListIndexedAsync<BookingStorageModel>("bookings"))
                rows.Add((row.Id, row.Document));
            return rows;
        }

        foreach (var bookingId in (await _store.GetIndexAsync("bookings")).Values.Distinct(StringComparer.Ordinal))
            rows.Add((bookingId, await _store.GetAsync<BookingStorageModel>("bookings", bookingId)));
        return rows;
    }

    public async Task MigrateBookingAsync(string bookingId, int year, BookingStorageModel? booking = null)
    {
        booking ??= await _store.GetAsync<BookingStorageModel>("bookings", bookingId);
        if (booking is null || booking.Year != year)
            return;
        if (string.IsNullOrWhiteSpace(booking.IssuedInvoiceNumber) && string.IsNullOrWhiteSpace(booking.PrintedInvoiceNumber))
            return;

        if (MigrationEntered is not null)
            await MigrationEntered(bookingId);

        var gate = _bookingMigrationGates.GetOrAdd(bookingId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            booking = await _store.GetAsync<BookingStorageModel>("bookings", bookingId);
            if (booking is null || booking.Year != year)
                return;
            var number = booking.IssuedInvoiceNumber ?? booking.PrintedInvoiceNumber;
            if (string.IsNullOrWhiteSpace(number))
                return;

            var documentId = MigratedDocumentId(bookingId);
            var existing = await FindMigratedDocumentAsync(bookingId, number, documentId)
                ?? await FindIssuedInvoiceAsync(bookingId);
            if (existing is not null)
            {
                await _sequences.EnsureAtLeastAsync(existing.PropertyId ?? "hotel", BillingDocumentType.Invoice, existing.FiscalYear, BillingSequenceStore.ParseSequence(number));
                return;
            }

            var stored = await BuildMigratedDocumentAsync(bookingId, year, booking);
            stored.Number = number;
            stored.State = BillingDocumentState.Issued;
            stored.IssuedUtc = _clock.UtcNow;
            stored.IssuedBy = "migration";
            stored.IdempotencyKey = "migrated-" + bookingId;
            var snapshot = ToSnapshot(documentId, stored);
            if (!await _store.ExistsAsync(DocumentCollection, documentId))
                await _store.PutAsync(DocumentCollection, documentId, stored, indexKey: MigratedIndexName(bookingId));
            if (!await _store.ExistsAsync(IssuedCollection, documentId))
                await _store.PutAsync(IssuedCollection, documentId, snapshot, indexKey: documentId);
            await _sequences.EnsureAtLeastAsync(stored.PropertyId ?? "hotel", BillingDocumentType.Invoice, stored.FiscalYear, BillingSequenceStore.ParseSequence(number));
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<BillingDocumentStorage?> FindIssuedInvoiceAsync(string bookingId)
    {
        foreach (var id in (await _store.GetIndexAsync(DocumentCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var current = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id);
            if (current is not null
                && string.Equals(current.BookingId, bookingId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
                && BillingDocumentState.IsIssuedFamily(current.State))
                return current;
        }

        return null;
    }

    private async Task<BillingDocumentStorage?> FindMigratedDocumentAsync(string bookingId, string number, string documentId)
    {
        var byId = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, documentId);
        if (byId is not null)
            return byId;

        foreach (var id in (await _store.GetIndexAsync(DocumentCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var current = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id);
            if (current is not null
                && string.Equals(current.BookingId, bookingId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.Number, number, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
                && BillingDocumentState.IsIssuedFamily(current.State))
                return current;
        }

        return null;
    }

    internal static string MigratedDocumentId(string bookingId)
        => "m" + bookingId;

    private static string MigratedIndexName(string bookingId)
        => "migrated-" + bookingId;

    private async Task<string> ResolveInvoiceFolioAsync(string bookingId, int year, string? requestedFolioId)
    {
        await EnsureBookingFoliosAsync(bookingId, year);
        if (!string.IsNullOrWhiteSpace(requestedFolioId) && await _store.ExistsAsync(FolioCollection, requestedFolioId))
            return requestedFolioId;

        var booking = await LoadBookingAsync(bookingId, year);
        var groupKey = GroupKeys.For(booking);
        if (!string.IsNullOrWhiteSpace(groupKey) && await HasIssuedGroupInvoiceAsync(bookingId))
            return GuestFolioId(bookingId);
        if (!string.IsNullOrWhiteSpace(groupKey))
            return GroupFolioId(groupKey);
        return DefaultFolioId(bookingId);
    }

    private static void AssertBillableDocument(BillingDocumentStorage document)
    {
        if (document.Lines.Count == 0)
            throw new BillingException("The folio has nothing to invoice.");
        var hasPrepaymentDeduction = document.PrepaymentDeductions.Count > 0;
        if (document.Lines.Any(line =>
            !string.Equals(line.ChargeKind, LedgerChargeKind.PrepaymentDeduction, StringComparison.OrdinalIgnoreCase)
            && (line.Gross < 0 || line.Net < 0 || line.Tax < 0)))
            throw new BillingException("An invoice cannot contain a negative line.");
        if (hasPrepaymentDeduction ? document.GrossTotal < 0 : document.GrossTotal <= 0)
            throw new BillingException("An invoice gross must be greater than zero.");
    }

    private async Task EnsurePostedAsync(string documentId, BillingDocumentStorage document)
    {
        if (string.IsNullOrWhiteSpace(document.BookingId) || document.GrossTotal == 0)
            return;

        var existing = await _ledger.GetEntriesForBookingAsync(document.BookingId, DateTime.MinValue, DateTime.MaxValue);
        if (existing.Any(line => string.Equals(line.SourceType, "billing-document", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(line.SourceId, documentId, StringComparison.OrdinalIgnoreCase)
                || (line.SourceId ?? "").StartsWith(documentId + ":", StringComparison.OrdinalIgnoreCase))))
            return;

        var chart = await _charts.CurrentAsync();
        var when = document.IssuedUtc ?? _clock.UtcNow;
        var credit = string.Equals(document.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase);
        if (credit)
        {
            if (!string.IsNullOrWhiteSpace(document.RelatedDocumentId))
            {
                var related = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, document.RelatedDocumentId);
                if (related is not null && IsPrepayment(related.Type))
                {
                    await PostPrepaymentCreditAsync(documentId, document, related, when);
                    return;
                }
            }
            if (existing.Any(line => string.Equals(line.ChargeKind, LedgerChargeKind.Adjustment, StringComparison.OrdinalIgnoreCase)
                || string.Equals(line.EntryType, "booking_policy_adjustment", StringComparison.OrdinalIgnoreCase)))
            {
                if (await IsDebtorDocumentAsync(document))
                {
                    var debtor = await ResolveDebtorAsync(document);
                    await _posting.PostBalancedAsync(
                        when,
                        "billing_credit_note",
                        "Credit note " + document.Number,
                        document.GrossTotal,
                        chart.GuestLedger,
                        "asset",
                        chart.AccountsReceivable,
                        "asset",
                        bookingId: document.BookingId,
                        payerName: document.Payer?.Name,
                        sourceType: "billing-document",
                        sourceId: documentId,
                        createdBy: document.IssuedBy,
                        printedInvoiceNumber: document.Number,
                        debtorId: debtor?.Id);
                }

                return;
            }

            await PostCreditReversalAsync(documentId, document, when);
            return;
        }

        if (IsPrepayment(document.Type))
        {
            await PostPrepaymentIssueAsync(documentId, document, when);
            return;
        }

        if (await IsDebtorDocumentAsync(document))
        {
            await PostDebtorInvoiceAsync(documentId, document, when);
            return;
        }

        await PostInvoiceStampAsync(documentId, document, when);
    }

    private async Task PostDebtorInvoiceAsync(string documentId, BillingDocumentStorage document, DateTime when)
    {
        var chart = await _charts.CurrentAsync();
        var debtor = await ResolveDebtorAsync(document);
        var due = DebtorDue(document);
        if (due <= 0)
            return;
        await _posting.PostBalancedAsync(
            when,
            "billing_invoice",
            "Invoice " + document.Number,
            due,
            chart.AccountsReceivable,
            "asset",
            chart.GuestLedger,
            "asset",
            bookingId: document.BookingId,
            payerName: document.Payer?.Name,
            sourceType: "billing-document",
            sourceId: documentId,
            createdBy: document.IssuedBy,
            printedInvoiceNumber: document.Number,
            debtorId: debtor?.Id);
    }

    private async Task PostCreditReversalAsync(string documentId, BillingDocumentStorage document, DateTime when)
    {
        var chart = await _charts.CurrentAsync();
        var debtor = await ResolveDebtorAsync(document);
        var receivable = debtor is null ? chart.GuestLedger : chart.AccountsReceivable;
        var index = 0;
        foreach (var line in document.Lines)
        {
            index++;
            if (line.Gross == 0)
                continue;
            var sourceId = documentId + ":" + index;
            if (line.CityTax)
            {
                await _posting.PostBalancedAsync(
                    when,
                    "billing_credit_note",
                    "Credit note " + document.Number,
                    line.Gross,
                    chart.CityTax,
                    "liability",
                    receivable,
                    "asset",
                    bookingId: document.BookingId,
                    sourceType: "billing-document",
                    sourceId: sourceId,
                    createdBy: document.IssuedBy,
                    debtorId: debtor?.Id);
                continue;
            }

            var money = line.CityTax
                ? BillingMoneyValue.CityTax(line.Gross)
                : BillingMoneyValue.From(line.Net, line.Tax, line.Gross);
            await _posting.ReverseExactAsync(
                when,
                "billing_credit_note",
                "Credit note " + document.Number,
                money,
                line.CityTax,
                receivable,
                "asset",
                line.ChargeKind == LedgerChargeKind.Extra ? chart.OtherIncome : chart.RoomRevenue,
                "revenue",
                chart.OutputTax,
                chart.CityTax,
                bookingId: document.BookingId,
                sourceType: "billing-document",
                sourceId: sourceId,
                createdBy: document.IssuedBy,
                debtorId: debtor?.Id);
        }
    }

    private async Task PostInvoiceStampAsync(string documentId, BillingDocumentStorage document, DateTime when)
    {
        var chart = await _charts.CurrentAsync();
        await _posting.PostBalancedAsync(
            when,
            "billing_invoice",
            "Invoice " + document.Number,
            document.GrossTotal,
            chart.GuestLedger,
            "asset",
            chart.GuestLedger,
            "asset",
            bookingId: document.BookingId,
            payerName: document.Payer?.Name,
            sourceType: "billing-document",
            sourceId: documentId,
            createdBy: document.IssuedBy,
            printedInvoiceNumber: document.Number);
    }

    private async Task<string?> ReusePrintedNumberAsync(BookingStorageModel booking, BillingDocumentStorage document)
    {
        if (!string.Equals(document.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase))
            return null;
        if (!string.IsNullOrWhiteSpace(document.GroupKey))
            return null;
        var number = booking.IssuedInvoiceNumber;
        if (string.IsNullOrWhiteSpace(number))
            return null;

        var others = await ListDocumentsAsync(document.BookingId, document.Year);
        if (others.Any(row => string.Equals(row.Number, number, StringComparison.OrdinalIgnoreCase)
            && BillingDocumentState.IsIssuedFamily(row.State)))
            return null;
        return number;
    }

    private async Task<(string? Id, BillingPartySnapshotStorage Snapshot)> ResolveFolioPayerAsync(BookingStorageModel booking, string? requestedPayerId)
    {
        var payerId = requestedPayerId;
        if (string.IsNullOrWhiteSpace(payerId))
        {
            var role = BookingParties.Find(BookingParties.Resolve(booking), BookingPartyRole.Payer);
            if (!string.IsNullOrWhiteSpace(role?.PayerId))
                payerId = role.PayerId;
            else if (!string.IsNullOrWhiteSpace(role?.ClientId) && !string.Equals(role.ClientId, booking.ClientId, StringComparison.OrdinalIgnoreCase))
            {
                var existingRolePayer = await FindPayerByClientAsync(role.ClientId, BillingPartyKind.Guest)
                    ?? await FindAnyPayerByClientAsync(role.ClientId);
                if (existingRolePayer is not null)
                    return existingRolePayer.Value;
                var createdRolePayer = await CreatePayerAsync(new BillingPayerWriteDto(Kind: BillingPartyKind.Guest, ClientId: role.ClientId));
                var roleSnapshot = await _store.GetAsync<BillingPayerStorage>(PayerCollection, createdRolePayer.Id!);
                return (createdRolePayer.Id, Snapshot(roleSnapshot ?? new BillingPayerStorage { Name = createdRolePayer.Name, Kind = createdRolePayer.Kind }));
            }
        }

        if (booking.BillingParties is not { Count: > 0 })
            payerId = First(payerId, booking.DefaultBillingPayerId);
        else if (string.IsNullOrWhiteSpace(payerId))
        {
            var role = BookingParties.Find(BookingParties.Resolve(booking), BookingPartyRole.Payer);
            if (!string.IsNullOrWhiteSpace(role?.ClientId))
            {
                var existingRolePayer = await FindPayerByClientAsync(role.ClientId, BillingPartyKind.Guest)
                    ?? await FindAnyPayerByClientAsync(role.ClientId);
                if (existingRolePayer is not null)
                    return existingRolePayer.Value;
                var createdRolePayer = await CreatePayerAsync(new BillingPayerWriteDto(Kind: BillingPartyKind.Guest, ClientId: role.ClientId));
                var roleSnapshot = await _store.GetAsync<BillingPayerStorage>(PayerCollection, createdRolePayer.Id!);
                return (createdRolePayer.Id, Snapshot(roleSnapshot ?? new BillingPayerStorage { Name = createdRolePayer.Name, Kind = createdRolePayer.Kind }));
            }
        }
        if (!string.IsNullOrWhiteSpace(payerId))
        {
            var stored = await _store.GetAsync<BillingPayerStorage>(PayerCollection, payerId);
            if (stored is not null)
                return (payerId, Snapshot(stored));
        }

        // If no explicit payer was given: if a booker exists, the invoice belongs to the booker
        // (and if the booker/booking is an OTA with a contract, the OTA is invoiced).
        var bookerOrOta = await ResolveBookerOrOtaPayerAsync(booking);
        if (bookerOrOta is not null)
            return bookerOrOta.Value;

        var guestId = booking.ClientId;
        if (!string.IsNullOrWhiteSpace(guestId))
        {
            var existing = await FindPayerByClientAsync(guestId, BillingPartyKind.Guest);
            if (existing is not null)
                return existing.Value;

            var created = await CreatePayerAsync(new BillingPayerWriteDto(Kind: BillingPartyKind.Guest, ClientId: guestId));
            booking.DefaultBillingPayerId ??= created.Id;
            booking.BillingPayerIds ??= [];
            if (!booking.BillingPayerIds.Contains(created.Id!, StringComparer.OrdinalIgnoreCase))
                booking.BillingPayerIds.Add(created.Id!);

            var snapshot = await _store.GetAsync<BillingPayerStorage>(PayerCollection, created.Id!);
            return (created.Id, Snapshot(snapshot ?? new BillingPayerStorage { Name = created.Name, Kind = created.Kind }));
        }

        // Empty stays empty: never invent a placeholder party name or address.
        return (null, new BillingPartySnapshotStorage());
    }

    private async Task<decimal> AppliedAmountAsync(string bookingId, BookingStorageModel booking)
    {
        var lines = (await _ledger.GetEntriesForBookingAsync(bookingId, DateTime.MinValue, DateTime.MaxValue))
            .Where(line => !string.Equals(line.SourceType, "billing-prepayment-payment", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(line.SourceType, "billing-prepayment-settlement", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(line.EntryType, "billing_prepayment_invoice", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(line.EntryType, "billing_prepayment_credit", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(line.EntryType, "billing_prepayment_refund", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var chart = await _charts.CurrentAsync();
        var totals = BookingLedgerTotals.From(lines, chart);
        var postedPrepaid = lines
            .Where(line => string.Equals(line.EntryType, "booking_prepaid", StringComparison.OrdinalIgnoreCase) && line.AccountCode == chart.GuestDeposits)
            .Sum(line => line.Credit - line.Debit);
        var fieldPrepaid = booking.PrepaidAmount is > 0 ? (decimal)booking.PrepaidAmount.Value : 0m;
        var unpostedPrepaid = fieldPrepaid > postedPrepaid ? fieldPrepaid - postedPrepaid : 0m;
        var applied = totals.PaymentsTotal - totals.RefundsTotal + totals.DepositsHeld + unpostedPrepaid;
        return applied < 0 ? 0 : applied;
    }

    private async Task SyncDefaultFolioPayerAsync(string bookingId, int year, BookingStorageModel booking)
    {
        await EnsureBookingFoliosAsync(bookingId, year);
        var folioId = DefaultFolioId(bookingId);
        var folio = await _store.GetAsync<BillingFolioStorage>(FolioCollection, folioId);
        if (folio is null || !folio.IsDefault)
            return;
        var payer = await ResolveFolioPayerAsync(booking, booking.DefaultBillingPayerId);
        folio.PayerId = payer.Id;
        folio.PayerKind = payer.Snapshot.Kind;
        folio.Name = payer.Snapshot.Name ?? folio.Name;
        await _store.UpdateAsync(FolioCollection, folioId, folio);
    }

    private async Task<decimal> FolioPrepaidAsync(string bookingId, BookingStorageModel booking, string? folioId)
    {
        var applied = await AppliedAmountAsync(bookingId, booking);
        if (applied <= 0)
            return 0;

        var already = 0m;
        foreach (var id in (await _store.GetIndexAsync(DocumentCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var document = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id);
            if (document is null
                || !string.Equals(document.BookingId, bookingId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(document.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
                || !BillingDocumentState.IsIssuedFamily(document.State))
                continue;
            already += document.PrepaidAmount;
        }

        var available = applied - already;
        if (available <= 0)
            return 0;

        var charges = await ChargesForBookingAsync(bookingId);
        var roomFolio = charges.FirstOrDefault(row =>
            row.Charge.Gross > 0
            && (string.Equals(row.Charge.ChargeKind, LedgerChargeKind.Stay, StringComparison.OrdinalIgnoreCase)
                || string.Equals(row.Charge.ChargeKind, LedgerChargeKind.Adjustment, StringComparison.OrdinalIgnoreCase))).Charge?.FolioId;
        if (string.IsNullOrWhiteSpace(roomFolio) || string.Equals(roomFolio, folioId, StringComparison.OrdinalIgnoreCase))
            return available;

        var roomStillOpen = charges.Any(row =>
            string.Equals(row.Charge.FolioId, roomFolio, StringComparison.OrdinalIgnoreCase)
            && BillingChargeMath.RemainingBillable(row.Charge) > 0);
        return roomStillOpen ? 0 : available;
    }

    private async Task<BillingDocumentStorage> BuildMigratedDocumentAsync(string bookingId, int year, BookingStorageModel booking)
    {
        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var currency = First(config.DefaultCurrency, config.Settings?.GetValueOrDefault("Currency"), "EUR")!;
        await EnsureBookingFoliosAsync(bookingId, year);
        var folioId = await ResolveInvoiceFolioAsync(bookingId, year, null);
        var folio = await _store.GetAsync<BillingFolioStorage>(FolioCollection, folioId);
        var payer = await ResolveFolioPayerAsync(booking, folio?.PayerId);
        var document = new BillingDocumentStorage
        {
            Type = BillingDocumentType.Invoice,
            State = BillingDocumentState.Draft,
            BookingId = bookingId,
            Year = year,
            FolioId = folioId,
            PropertyId = await PropertyIdAsync(booking),
            FiscalYear = booking.Year > 0 ? booking.Year : _clock.UtcNow.Year,
            PayerId = payer.Id,
            PayerExplicit = true,
            Currency = currency,
            BaseCurrency = currency,
            ExchangeRate = 1,
            CurrencyDecimals = BillingMoney.Decimals(currency),
            CreatedUtc = _clock.UtcNow,
            Payer = payer.Snapshot,
            Seller = SellerFrom(config),
            PrepaidAmount = await FolioPrepaidAsync(bookingId, booking, folioId),
            ArrivalDate = booking.ActualArrivalDate ?? booking.ArrivalDate,
            DepartureDate = booking.ActualDepartureDate ?? booking.DepartureDate
        };
        await FillFromFolioChargesAsync(document);
        if (document.Lines.Count == 0 || document.GrossTotal <= 0)
        {
            var gross = Convert.ToDecimal(booking.TariffTotalPrice ?? 0);
            if (gross <= 0)
                gross = 0.01m;
            document.Lines =
            [
                new BillingLineStorage
                {
                    Description = "Migrated invoice",
                    Quantity = 1,
                    UnitAmount = gross,
                    Net = gross,
                    Tax = 0,
                    Gross = gross,
                    ChargeKind = LedgerChargeKind.Stay,
                    BaseNet = gross,
                    BaseGross = gross
                }
            ];
            BillingTax.StampTotals(document);
        }

        return document;
    }

    /// <summary>
    /// Resolves the invoice recipient:
    /// 1. Explicit InvoiceRecipient party role if given.
    /// 2. Else if a booker exists, the invoice belongs to the booker (and if the booker/channel is an OTA with a contract, the OTA is invoiced).
    /// 3. Else the guest is the payer/recipient (returns null when identical to payer).
    /// </summary>
    private async Task<BillingPartySnapshotStorage?> ResolveRecipientAsync(BookingStorageModel booking, BillingPartySnapshotStorage? payer)
    {
        var explicitParties = booking.BillingParties is { Count: > 0 };
        if (explicitParties)
        {
            var explicitRole = BookingParties.Find(BookingParties.Resolve(booking), BookingPartyRole.InvoiceRecipient);
            if (explicitRole is not null)
            {
                var explicitRecipient = await ResolvePartySnapshotAsync(explicitRole.PayerId, explicitRole.ClientId);
                if (explicitRecipient is not null && !SameParty(explicitRecipient, payer))
                    return explicitRecipient;
                return null;
            }
        }

        var bookerOrOta = await ResolveBookerOrOtaPayerAsync(booking);
        if (bookerOrOta is not null && !SameParty(bookerOrOta.Value.Snapshot, payer))
            return bookerOrOta.Value.Snapshot;

        return null;
    }

    private async Task<BillingPartySnapshotStorage?> ResolvePartySnapshotAsync(string? payerId, string? clientId)
    {
        if (!string.IsNullOrWhiteSpace(payerId))
        {
            var stored = await _store.GetAsync<BillingPayerStorage>(PayerCollection, payerId);
            if (stored is not null)
                return Snapshot(stored);
        }
        else if (!string.IsNullOrWhiteSpace(clientId))
        {
            var client = await _store.GetAsync<ClientStorageModel>("clients", clientId);
            if (client is not null)
            {
                return new BillingPartySnapshotStorage
                {
                    Name = Blank(string.Join(" ", new[] { client.FirstName, client.LastName }.Where(part => !string.IsNullOrWhiteSpace(part)))),
                    Street = Blank(client.Street),
                    StreetNumber = Blank(client.StreetNumber),
                    PostalCode = Blank(client.PostalCode),
                    City = Blank(client.City),
                    Region = Blank(client.Region),
                    Country = Blank(client.Nation),
                    VatNumber = Blank(client.VatNumber),
                    TaxId = Blank(client.TaxCode),
                    CodiceFiscale = Blank(client.TaxCode),
                    Language = Blank(client.Language)
                };
            }
        }
        return null;
    }

    /// <summary>
    /// Resolves the booker or contracted OTA payer for a booking when no explicit payer was supplied:
    /// - Explicit Booker role in BillingParties (if it points to an OTA payer or another payer/client).
    /// - OTA channel booking with a contracted OTA payer (Kind = Ota matching booking.Source).
    /// - Non-empty booking.BookerId differing from the guest.
    /// </summary>
    private async Task<(string? Id, BillingPartySnapshotStorage Snapshot)?> ResolveBookerOrOtaPayerAsync(BookingStorageModel booking)
    {
        // 1. Explicit Booker role in BillingParties
        if (booking.BillingParties is { Count: > 0 })
        {
            var bookerRole = BookingParties.Find(BookingParties.Resolve(booking), BookingPartyRole.Booker);
            if (bookerRole is not null)
            {
                if (!string.IsNullOrWhiteSpace(bookerRole.PayerId))
                {
                    var stored = await _store.GetAsync<BillingPayerStorage>(PayerCollection, bookerRole.PayerId);
                    if (stored is not null)
                        return (bookerRole.PayerId, Snapshot(stored));
                }
                else if (!string.IsNullOrWhiteSpace(bookerRole.ClientId)
                    && !string.Equals(bookerRole.ClientId, booking.ClientId, StringComparison.OrdinalIgnoreCase))
                {
                    return await FindOrCreateClientPayerAsync(bookerRole.ClientId);
                }
            }
        }

        // 2. Contracted OTA channel (booking.Source matches an OTA payer with ChannelCode)
        if (!string.IsNullOrWhiteSpace(booking.Source))
        {
            var otaPayer = await FindOtaPayerByChannelAsync(booking.Source);
            if (otaPayer is not null)
                return otaPayer;
        }

        // 3. BookerId set on the booking (and different from the guest)
        if (!string.IsNullOrWhiteSpace(booking.BookerId)
            && !string.Equals(booking.BookerId, booking.ClientId, StringComparison.OrdinalIgnoreCase))
        {
            return await FindOrCreateClientPayerAsync(booking.BookerId);
        }

        return null;
    }

    private async Task<(string? Id, BillingPartySnapshotStorage Snapshot)?> FindOtaPayerByChannelAsync(string channelSource)
    {
        var source = channelSource.Trim();
        foreach (var id in (await _store.GetIndexAsync(PayerCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var stored = await _store.GetAsync<BillingPayerStorage>(PayerCollection, id);
            if (stored is null || !string.Equals(stored.Kind, BillingPartyKind.Channel, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(stored.ChannelCode)
                && string.Equals(stored.ChannelCode.Trim(), source, StringComparison.OrdinalIgnoreCase))
                return (id, Snapshot(stored));
        }
        return null;
    }

    private async Task<(string? Id, BillingPartySnapshotStorage Snapshot)> FindOrCreateClientPayerAsync(string clientId)
    {
        var existing = await FindAnyPayerByClientAsync(clientId);
        if (existing is not null)
            return existing.Value;
        var client = await _store.GetAsync<ClientStorageModel>("clients", clientId);
        var kind = client is { CommissionPercent: > 0 } ? BillingPartyKind.TravelAgency : BillingPartyKind.Guest;
        var created = await CreatePayerAsync(new BillingPayerWriteDto(Kind: kind, ClientId: clientId));
        var stored = await _store.GetAsync<BillingPayerStorage>(PayerCollection, created.Id!);
        return (created.Id, Snapshot(stored ?? new BillingPayerStorage { Name = created.Name, Kind = created.Kind }));
    }

    private async Task ApplyActiveAddOnLinesAsync(string documentId, BillingDocumentStorage stored, SystemConfiguration config, string clerk)
    {
        if (_einvoiceFormats.Count == 0 || !IsInvoiceOrFinal(stored.Type))
            return;

        var currency = stored.Currency ?? "EUR";
        var baseCurrency = stored.BaseCurrency ?? currency;
        var previewDto = await ToDocumentDtoAsync(documentId, stored);
        var addedAny = false;
        var addonIdx = 0;

        foreach (var format in _einvoiceFormats)
        {
            if (!format.IsActive(config))
                continue;
            var extras = format.GetAdditionalInvoiceLines(previewDto, config);
            if (extras is not { Count: > 0 })
                continue;

            var chart = await _charts.CurrentAsync();
            foreach (var extra in extras)
            {
                var amount = BillingMoney.Round(extra.Amount, currency);
                if (amount <= 0)
                    continue;

                var lineNumber = stored.Lines.Count + 1;
                var baseAmt = BillingMoney.ToBase(amount, stored.ExchangeRate, baseCurrency);
                stored.Lines.Add(new BillingLineStorage
                {
                    Description = extra.Description,
                    Quantity = 1,
                    UnitAmount = amount,
                    Net = amount,
                    Tax = 0m,
                    Gross = amount,
                    TaxCategory = extra.TaxCategory,
                    TaxRate = 0m,
                    ExemptionReason = extra.ExemptionReason,
                    CityTax = false,
                    BaseNet = baseAmt,
                    BaseTax = 0m,
                    BaseGross = baseAmt,
                    ChargeKind = LedgerChargeKind.Other
                });

                if (!string.IsNullOrWhiteSpace(stored.FolioId))
                {
                    var chargeKey = "ch-addon-" + SanitizeId(documentId) + "-" + addonIdx;
                    var charge = new BillingChargeStorage
                    {
                        FolioId = stored.FolioId,
                        BookingId = stored.BookingId,
                        Year = stored.Year,
                        GroupKey = stored.GroupKey,
                        ChargeKind = LedgerChargeKind.Other,
                        Description = extra.Description,
                        Quantity = 1,
                        UnitAmount = amount,
                        Net = amount,
                        Tax = 0m,
                        Gross = amount,
                        TaxCategory = extra.TaxCategory,
                        TaxRate = 0m,
                        ExemptionReason = extra.ExemptionReason,
                        CityTax = false,
                        BaseNet = baseAmt,
                        BaseTax = 0m,
                        BaseGross = baseAmt,
                        InvoicedDocumentId = documentId,
                        Allocations = [new BillingChargeAllocationStorage { DocumentId = documentId, Line = lineNumber, InvoicedGross = amount }]
                    };
                    await _store.PutAsync(ChargeCollection, chargeKey, charge, indexKey: chargeKey);
                }

                await _posting.PostBalancedAsync(
                    stored.IssuedUtc ?? _clock.UtcNow,
                    "addon_surcharge",
                    extra.Description,
                    amount,
                    chart.GuestLedger,
                    "asset",
                    chart.OtherIncome,
                    "revenue",
                    bookingId: stored.BookingId,
                    payerName: stored.Payer?.Name,
                    sourceType: "addon-surcharge",
                    sourceId: documentId + ":addon:" + addonIdx,
                    createdBy: clerk);

                addonIdx++;
                addedAny = true;
            }
        }

        if (addedAny)
            BillingTax.StampTotals(stored);
    }

    private static bool SameParty(BillingPartySnapshotStorage left, BillingPartySnapshotStorage? right)
        => right is not null
            && string.Equals(left.Name ?? "", right.Name ?? "", StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.VatNumber ?? "", right.VatNumber ?? "", StringComparison.OrdinalIgnoreCase);

    private async Task<(string? Id, BillingPartySnapshotStorage Snapshot)?> FindAnyPayerByClientAsync(string clientId)
    {
        foreach (var id in (await _store.GetIndexAsync(PayerCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var stored = await _store.GetAsync<BillingPayerStorage>(PayerCollection, id);
            if (stored is not null && string.Equals(stored.ClientId, clientId, StringComparison.OrdinalIgnoreCase))
                return (id, Snapshot(stored));
        }

        return null;
    }

    private async Task<(string? Id, BillingPartySnapshotStorage Snapshot)?> FindPayerByClientAsync(string clientId, string kind)
    {
        foreach (var id in (await _store.GetIndexAsync(PayerCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var stored = await _store.GetAsync<BillingPayerStorage>(PayerCollection, id);
            if (stored is null)
                continue;
            if (string.Equals(stored.ClientId, clientId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(stored.Kind, kind, StringComparison.OrdinalIgnoreCase))
                return (id, Snapshot(stored));
        }

        return null;
    }

    private async Task<BillingPayerStorage> HydratePayerAsync(BillingPayerWriteDto request)
    {
        var stored = new BillingPayerStorage
        {
            Kind = request.Kind,
            ClientId = Blank(request.ClientId),
            ChannelCode = Blank(request.ChannelCode),
            Name = Blank(request.Name),
            Street = Blank(request.Street),
            StreetNumber = Blank(request.StreetNumber),
            PostalCode = Blank(request.PostalCode),
            City = Blank(request.City),
            Region = Blank(request.Region),
            Country = Blank(request.Country),
            VatNumber = Blank(request.VatNumber),
            TaxId = Blank(request.TaxId),
            CodiceFiscale = Blank(request.CodiceFiscale),
            SdiCode = Blank(request.SdiCode),
            Pec = Blank(request.Pec),
            Nif = Blank(request.Nif),
            Language = Blank(request.Language),
            Currency = Blank(request.Currency)
        };

        if (!string.IsNullOrWhiteSpace(stored.ClientId))
        {
            var client = await _store.GetAsync<ClientStorageModel>("clients", stored.ClientId);
            if (client is not null)
            {
                stored.Name ??= FormatName(client);
                stored.Street ??= client.Street;
                stored.StreetNumber ??= client.StreetNumber;
                stored.PostalCode ??= client.PostalCode;
                stored.City ??= client.City;
                stored.Region ??= client.Region;
                stored.Country ??= client.Nation;
                stored.VatNumber ??= client.VatNumber;
                stored.TaxId ??= client.TaxCode;
                stored.CodiceFiscale ??= client.TaxCode;
                stored.Nif ??= client.TaxCode;
                stored.Language ??= client.Language;
            }
        }

        stored.Language = NormalizeLanguage(stored.Language);
        stored.Name ??= stored.ChannelCode;
        return stored;
    }

    private async Task<BookingStorageModel> LoadBookingAsync(string bookingId, int year)
    {
        var booking = await _store.GetAsync<BookingStorageModel>("bookings", bookingId);
        if (booking is null || booking.Year != year)
            throw new BillingException("Booking not found.", 404);
        return booking;
    }

    private async Task<string> PropertyIdAsync(BookingStorageModel booking)
    {
        if (string.IsNullOrWhiteSpace(booking.RoomId))
            return "hotel";
        var room = await _store.GetAsync<RoomStorageModel>("rooms", booking.RoomId);
        return BillingSequenceStore.Sanitize(room?.HouseNumber);
    }

    private async Task<BillingDocumentDto> ToDocumentDtoAsync(string id, BillingDocumentStorage stored)
    {
        var snapshot = BillingDocumentState.IsIssuedFamily(stored.State)
            ? await _store.GetAsync<BillingIssuedSnapshotStorage>(IssuedCollection, id)
            : null;
        if (snapshot is not null)
        {
            stored.Lines = snapshot.Lines;
            stored.TaxBreakdown = snapshot.TaxBreakdown;
            stored.Payer = snapshot.Payer;
            stored.Seller = snapshot.Seller;
            stored.InvoiceRecipient = snapshot.InvoiceRecipient;
            stored.NetTotal = snapshot.NetTotal;
            stored.TaxTotal = snapshot.TaxTotal;
            stored.CityTaxTotal = snapshot.CityTaxTotal;
            stored.GrossTotal = snapshot.GrossTotal;
            stored.Number = snapshot.Number;
            stored.PrepaidAmount = snapshot.PrepaidAmount;
            stored.ArrivalDate = snapshot.ArrivalDate;
            stored.DepartureDate = snapshot.DepartureDate;
            stored.GroupKey = snapshot.GroupKey ?? stored.GroupKey;
            stored.BookingIds = snapshot.BookingIds ?? stored.BookingIds;
            stored.RelatedNumber = snapshot.RelatedNumber ?? stored.RelatedNumber;
            stored.CommissionAmount = snapshot.CommissionAmount;
            stored.CommissionChannel = snapshot.CommissionChannel;
            stored.DueDate = snapshot.DueDate ?? stored.DueDate;
            stored.PaymentTermsDays = snapshot.PaymentTermsDays > 0 ? snapshot.PaymentTermsDays : stored.PaymentTermsDays;
            stored.DebtorId = snapshot.DebtorId ?? stored.DebtorId;
            if (snapshot.PrepaymentDeductions.Count > 0)
                stored.PrepaymentDeductions = snapshot.PrepaymentDeductions;
        }

        return new BillingDocumentDto(
            id,
            stored.Type,
            stored.State,
            stored.BookingId,
            stored.Year,
            stored.FolioId,
            stored.PropertyId,
            stored.FiscalYear,
            stored.PayerId,
            stored.Number,
            stored.RelatedDocumentId,
            stored.RelationType,
            stored.Currency,
            stored.BaseCurrency,
            stored.ExchangeRate,
            stored.CurrencyDecimals,
            stored.NetTotal,
            stored.TaxTotal,
            stored.CityTaxTotal,
            stored.GrossTotal,
            stored.BaseNetTotal,
            stored.BaseTaxTotal,
            stored.BaseGrossTotal,
            stored.CreatedUtc,
            stored.IssuedUtc,
            stored.IssuedBy,
            stored.IdempotencyKey,
            ToPartyDto(stored.Payer),
            ToPartyDto(stored.Seller),
            stored.Lines.Select(ToLineDto).ToList(),
            stored.TaxBreakdown.Select(ToTaxDto).ToList(),
            stored.PrepaidAmount,
            stored.ArrivalDate,
            stored.DepartureDate,
            ToPartyDto(stored.InvoiceRecipient),
            stored.GroupKey,
            stored.BookingIds,
            stored.RelatedNumber,
            stored.CommissionAmount,
            stored.CommissionChannel,
            stored.DueDate,
            stored.PaymentTermsDays,
            stored.DebtorId,
            stored.PaidAmount,
            stored.DeductedAmount,
            stored.PrepaymentDeductions.Count > 0
                ? stored.PrepaymentDeductions.Select(d => new BillingPrepaymentDeductionDto(d.PrepaymentDocumentId, d.PrepaymentNumber, d.Net, d.Tax, d.Gross, d.TaxRate, d.TaxCategory)).ToList()
                : null);
    }

    private static BillingIssuedSnapshotStorage ToSnapshot(string id, BillingDocumentStorage stored) => new()
    {
        DocumentId = id,
        Type = stored.Type,
        Number = stored.Number,
        BookingId = stored.BookingId,
        Year = stored.Year,
        FolioId = stored.FolioId,
        PropertyId = stored.PropertyId,
        FiscalYear = stored.FiscalYear,
        RelatedDocumentId = stored.RelatedDocumentId,
        RelationType = stored.RelationType,
        Currency = stored.Currency,
        BaseCurrency = stored.BaseCurrency,
        ExchangeRate = stored.ExchangeRate,
        CurrencyDecimals = stored.CurrencyDecimals,
        NetTotal = stored.NetTotal,
        TaxTotal = stored.TaxTotal,
        CityTaxTotal = stored.CityTaxTotal,
        GrossTotal = stored.GrossTotal,
        BaseNetTotal = stored.BaseNetTotal,
        BaseTaxTotal = stored.BaseTaxTotal,
        BaseGrossTotal = stored.BaseGrossTotal,
        IssuedUtc = stored.IssuedUtc ?? DateTime.UtcNow,
        IssuedBy = stored.IssuedBy,
        Payer = stored.Payer,
        Seller = stored.Seller,
        Lines = stored.Lines,
        TaxBreakdown = stored.TaxBreakdown,
        PrepaidAmount = stored.PrepaidAmount,
        ArrivalDate = stored.ArrivalDate,
        DepartureDate = stored.DepartureDate,
        InvoiceRecipient = stored.InvoiceRecipient,
        GroupKey = stored.GroupKey,
        BookingIds = stored.BookingIds,
        RelatedNumber = stored.RelatedNumber,
        CommissionAmount = stored.CommissionAmount,
        CommissionChannel = stored.CommissionChannel,
        DueDate = stored.DueDate,
        PaymentTermsDays = stored.PaymentTermsDays,
        DebtorId = stored.DebtorId,
        PrepaymentDeductions = stored.PrepaymentDeductions
    };

    private static BillingPartySnapshotStorage SellerFrom(SystemConfiguration config)
    {
        var settings = config.Settings ?? new Dictionary<string, string>();
        return new BillingPartySnapshotStorage
        {
            Name = settings.GetValueOrDefault("HotelName"),
            Street = settings.GetValueOrDefault("HotelAddress"),
            PostalCode = settings.GetValueOrDefault("HotelPostalCode") ?? settings.GetValueOrDefault("HotelPostcode"),
            City = settings.GetValueOrDefault("HotelCity"),
            VatNumber = settings.GetValueOrDefault("HotelVatNumber"),
            Email = settings.GetValueOrDefault("HotelEmail"),
            Country = settings.GetValueOrDefault("HotelCountry") ?? settings.GetValueOrDefault("Country"),
            Language = "en"
        };
    }

    private static BillingPartySnapshotStorage Snapshot(BillingPayerStorage payer) => new()
    {
        Name = payer.Name,
        Street = payer.Street,
        StreetNumber = payer.StreetNumber,
        PostalCode = payer.PostalCode,
        City = payer.City,
        Region = payer.Region,
        Country = payer.Country,
        VatNumber = payer.VatNumber,
        TaxId = payer.TaxId,
        CodiceFiscale = payer.CodiceFiscale,
        SdiCode = payer.SdiCode,
        Pec = payer.Pec,
        Nif = payer.Nif,
        Language = NormalizeLanguage(payer.Language),
        Kind = payer.Kind
    };

    private static BillingPayerDto ToPayerDto(string id, BillingPayerStorage stored) => new(
        id, stored.Kind, stored.ClientId, stored.ChannelCode, stored.Name, stored.Street, stored.StreetNumber,
        stored.PostalCode, stored.City, stored.Region, stored.Country, stored.VatNumber, stored.TaxId,
        stored.CodiceFiscale, stored.SdiCode, stored.Pec, stored.Nif, stored.Language, stored.Currency);

    private static BillingPartySnapshotDto? ToPartyDto(BillingPartySnapshotStorage? stored)
        => stored is null ? null : new(stored.Name, stored.Street, stored.StreetNumber, stored.PostalCode, stored.City, stored.Region, stored.Country, stored.VatNumber, stored.TaxId, stored.CodiceFiscale, stored.SdiCode, stored.Pec, stored.Nif, stored.Language, stored.Email, stored.Kind);

    private static BillingLineDto ToLineDto(BillingLineStorage line) => new(
        line.Description, line.Quantity, line.UnitAmount, line.Net, line.Tax, line.Gross, line.TaxCategory, line.TaxRate, line.ExemptionReason, line.CityTax, line.BaseNet, line.BaseTax, line.BaseGross, line.ChargeKind, line.ChargeId);

    private static BillingTaxBreakdownDto ToTaxDto(BillingTaxBreakdownStorage row) => new(
        row.TaxCategory, row.TaxRate, row.Net, row.Tax, row.Gross, row.ExemptionReason, row.CityTax, row.BaseNet, row.BaseTax, row.BaseGross);

    private static string DocumentIndexName(BillingDocumentStorage document)
        => $"{document.Year}_{document.BookingId}_{document.Type}_{Guid.NewGuid():N}";

    private static string PayerIndexName(BillingPayerStorage stored)
        => $"{stored.Kind}_{stored.ClientId ?? stored.ChannelCode ?? stored.Name}_{Guid.NewGuid():N}";

    private static string FormatName(ClientStorageModel client)
        => string.Join(" ", new[] { client.Title, client.FirstName, client.LastName }.Where(part => !string.IsNullOrWhiteSpace(part)));

    public static string NormalizeLanguage(string? language)
    {
        var value = (language ?? "en").Trim().ToLowerInvariant();
        if (value.StartsWith("it")) return "it";
        if (value.StartsWith("es")) return "es";
        if (value.StartsWith("de")) return "de";
        return "en";
    }

    public static string TemplateFor(string? language, string? documentType)
    {
        var lang = NormalizeLanguage(language);
        if (string.Equals(documentType, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(documentType))
        {
            return lang switch
            {
                "de" => "rechnung",
                "it" => "fattura",
                "es" => "factura",
                _ => "invoice"
            };
        }

        return lang switch
        {
            "de" => "rechnung",
            "it" => "fattura",
            "es" => "factura",
            _ => "invoice"
        };
    }

    public DateOnly AsOfDate() => DateOnly.FromDateTime(_clock.UtcNow);

    public static string StatementTemplateFor(string? language)
    {
        return NormalizeLanguage(language) switch
        {
            "de" => "kontoauszug",
            "it" => "estratto",
            "es" => "extracto",
            _ => "statement"
        };
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? First(params string?[] values)
        => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}

public sealed class BillingException : InvalidOperationException
{
    public BillingException(string message, int statusCode = 400) : base(message)
    {
        StatusCode = statusCode;
    }

    public int StatusCode { get; }
}
