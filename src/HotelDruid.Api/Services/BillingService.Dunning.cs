using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

public sealed partial class BillingService
{
    public const string DunningDocumentCollection = "billing_dunning_documents";
    public const string DunningRunCollection = "billing_dunning_runs";
    public const string DunningDocumentTypeName = "Dunning";

    public static readonly IReadOnlyList<BillingDunningLevelDto> DefaultDunningLevels =
    [
        new(1, "Reminder", 7, 0m),
        new(2, "First notice", 21, 0m),
        new(3, "Final notice", 35, 0m)
    ];

    public static string DunningTemplateFor(string? language) => NormalizeLanguage(language) switch
    {
        "de" => "mahnung",
        "it" => "sollecito",
        "es" => "reclamacion",
        _ => "dunning"
    };

    public async Task<BillingDebtorDto> PauseDebtorDunningAsync(string debtorId, BillingDunningPauseRequest request)
    {
        var debtor = await _store.GetAsync<BillingDebtorStorage>(DebtorCollection, debtorId)
            ?? throw new BillingException("Debtor not found.", 404);
        debtor.DunningPaused = request.Paused;
        debtor.DunningPauseReason = request.Paused ? Blank(request.Reason) : null;
        await _store.UpdateAsync(DebtorCollection, debtorId, debtor);
        return await ToDebtorDtoAsync(debtorId, debtor);
    }

    public async Task<BillingOpenItemDto> PauseOpenItemDunningAsync(string invoiceId, BillingDunningPauseRequest request)
    {
        await EnsureGuestOpenItemForInvoiceAsync(invoiceId);
        var itemId = OpenItemId(invoiceId);
        var item = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, itemId)
            ?? throw new BillingException("Open item not found.", 404);
        item.DunningPaused = request.Paused;
        item.DunningPauseReason = request.Paused ? Blank(request.Reason) : null;
        await _store.UpdateAsync(OpenItemCollection, itemId, item);
        return ToOpenItemDto(item);
    }

    public async Task<List<BillingDunningPreviewItemDto>> PreviewDunningAsync(string? propertyId = null)
    {
        await RecoverWriteAheadAsync();
        await SyncGuestOpenItemsForDunningAsync();
        var asOf = AsOfDate();
        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var items = new List<BillingDunningPreviewItemDto>();

        foreach (var id in (await _store.GetIndexAsync(OpenItemCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var item = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, id);
            if (item is null || item.OpenAmount <= 0 || string.IsNullOrWhiteSpace(item.InvoiceId))
                continue;

            var itemProp = string.IsNullOrWhiteSpace(item.PropertyId) ? "hotel" : BillingSequenceStore.Sanitize(item.PropertyId);
            if (!string.IsNullOrWhiteSpace(propertyId)
                && !string.Equals(itemProp, BillingSequenceStore.Sanitize(propertyId), StringComparison.OrdinalIgnoreCase))
                continue;

            var eval = await EvaluateOpenItemForDunningAsync(item, config, itemProp, asOf);
            if (eval is not null)
                items.Add(eval.Preview);
        }

        return items.OrderByDescending(i => i.DaysOverdue).ThenBy(i => i.InvoiceNumber).ToList();
    }

    public async Task<BillingDunningRunResultDto> RunDunningAsync(string? propertyId = null, string? createdBy = null)
    {
        await RecoverWriteAheadAsync();
        var scope = string.IsNullOrWhiteSpace(propertyId) ? "hotel" : BillingSequenceStore.Sanitize(propertyId);
        var gate = IssueGate("dunning:" + scope);
        await gate.WaitAsync();
        try
        {
            return await RunUnitAsync("dunning-" + scope, () => RunDunningLockedAsync(propertyId, createdBy));
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<BillingDunningRunResultDto> RunDunningLockedAsync(string? propertyId, string? createdBy)
    {
        await SyncGuestOpenItemsForDunningAsync();
        var asOf = AsOfDate();
        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var chart = await _charts.CurrentAsync();
        var actor = First(createdBy, RequestActor.KnownName(_http?.HttpContext), "billing");

        var evaluated = 0;
        var skippedPaused = 0;
        var issuedDocs = new List<BillingDunningDocumentDto>();

        foreach (var id in (await _store.GetIndexAsync(OpenItemCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var item = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, id);
            if (item is null || item.OpenAmount <= 0 || string.IsNullOrWhiteSpace(item.InvoiceId))
                continue;

            var itemProp = string.IsNullOrWhiteSpace(item.PropertyId) ? "hotel" : BillingSequenceStore.Sanitize(item.PropertyId);
            if (!string.IsNullOrWhiteSpace(propertyId)
                && !string.Equals(itemProp, BillingSequenceStore.Sanitize(propertyId), StringComparison.OrdinalIgnoreCase))
                continue;

            var eval = await EvaluateOpenItemForDunningAsync(item, config, itemProp, asOf);
            if (eval is null)
                continue;
            evaluated++;

            if (eval.Preview.Paused)
            {
                skippedPaused++;
                continue;
            }
            if (!eval.Preview.Eligible)
                continue;

            // Idempotency: skip if already dunned at this level or already dunned today
            if (item.DunningHistory.Any(h => h.Level == eval.Preview.NextLevel || h.Date == asOf))
                continue;

            var currency = item.Currency ?? First(config.DefaultCurrency, config.Settings?.GetValueOrDefault("Currency"), "EUR")!;
            var fiscalYear = asOf.Year;
            var (_, refNumber) = await _sequences.AllocateAsync(
                itemProp,
                DunningDocumentTypeName,
                fiscalYear,
                "DUN-",
                "{prefix}{year}-{sequence:00000}");

            var fee = eval.Preview.FeeAmount;
            var interest = eval.Preview.InterestAmount;
            var totalDue = BillingMoney.Round(item.OpenAmount + fee + interest, currency);

            var doc = new BillingDunningDocumentStorage
            {
                ReferenceNumber = refNumber,
                InvoiceId = item.InvoiceId,
                InvoiceNumber = item.Number,
                DebtorId = item.DebtorId,
                PayerId = item.PayerId,
                PayerName = eval.Preview.PayerName,
                PayerKind = eval.Preview.PayerKind,
                BookingId = item.BookingId,
                Year = item.Year,
                PropertyId = itemProp,
                Level = eval.Preview.NextLevel,
                LevelName = eval.Preview.NextLevelName,
                IssueDate = asOf,
                DueDate = item.DueDate,
                DaysOverdue = eval.Preview.DaysOverdue,
                OpenAmount = item.OpenAmount,
                FeeAmount = fee,
                InterestAmount = interest,
                TotalDue = totalDue,
                Currency = currency,
                Language = NormalizeLanguage(eval.Language),
                CreatedUtc = _clock.UtcNow,
                CreatedBy = actor
            };

            var docId = await _store.CreateAsync(DunningDocumentCollection, "dun-" + SanitizeId(item.InvoiceId) + "-l" + doc.Level, doc);

            // Post optional dunning fee / statutory late interest via IFinancialPostingService
            var receivableAccount = !string.IsNullOrWhiteSpace(item.DebtorId) ? chart.AccountsReceivable : chart.GuestLedger;
            if (fee > 0)
            {
                await _posting.PostBalancedAsync(
                    doc.CreatedUtc,
                    "billing_dunning_fee",
                    $"Dunning fee ({doc.LevelName}) {doc.ReferenceNumber}",
                    fee,
                    receivableAccount,
                    "asset",
                    chart.OtherIncome,
                    "revenue",
                    bookingId: item.BookingId,
                    payerName: doc.PayerName,
                    sourceType: "billing-dunning",
                    sourceId: docId + ":fee",
                    createdBy: actor,
                    debtorId: item.DebtorId);
                item.OpenAmount = BillingMoney.Round(item.OpenAmount + fee, currency);
            }

            if (interest > 0)
            {
                await _posting.PostBalancedAsync(
                    doc.CreatedUtc,
                    "billing_dunning_interest",
                    $"Late interest ({doc.LevelName}) {doc.ReferenceNumber}",
                    interest,
                    receivableAccount,
                    "asset",
                    chart.OtherIncome,
                    "revenue",
                    bookingId: item.BookingId,
                    payerName: doc.PayerName,
                    sourceType: "billing-dunning",
                    sourceId: docId + ":interest",
                    createdBy: actor,
                    debtorId: item.DebtorId);
                item.OpenAmount = BillingMoney.Round(item.OpenAmount + interest, currency);
            }

            item.DunningLevel = doc.Level;
            item.LastDunnedUtc = doc.CreatedUtc;
            item.DunningHistory.Add(new BillingDunningHistoryStorage
            {
                Level = doc.Level,
                LevelName = doc.LevelName,
                Date = asOf,
                DunningDocumentId = docId,
                ReferenceNumber = refNumber,
                FeeAmount = fee,
                InterestAmount = interest
            });
            await _store.UpdateAsync(OpenItemCollection, id, item);
            issuedDocs.Add(ToDunningDocumentDto(docId, doc));
        }

        var runRecord = new BillingDunningRunStorage
        {
            RunUtc = _clock.UtcNow,
            AsOf = asOf,
            TriggeredBy = actor,
            PropertyId = string.IsNullOrWhiteSpace(propertyId) ? null : BillingSequenceStore.Sanitize(propertyId),
            EvaluatedCount = evaluated,
            IssuedCount = issuedDocs.Count,
            SkippedPausedCount = skippedPaused,
            DocumentIds = issuedDocs.Select(d => d.Id!).Where(x => !string.IsNullOrWhiteSpace(x)).ToList()
        };
        var runKey = $"run-{asOf:yyyyMMdd}-{Guid.NewGuid():N}";
        await _store.CreateAsync(DunningRunCollection, runKey, runRecord);

        return new BillingDunningRunResultDto(asOf, evaluated, issuedDocs.Count, skippedPaused, issuedDocs);
    }

    public async Task<List<BillingDunningRunRecordDto>> ListDunningRunsAsync()
    {
        var list = new List<BillingDunningRunRecordDto>();
        foreach (var id in (await _store.GetIndexAsync(DunningRunCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var row = await _store.GetAsync<BillingDunningRunStorage>(DunningRunCollection, id);
            if (row is null)
                continue;
            list.Add(new BillingDunningRunRecordDto(
                id, row.RunUtc, row.AsOf, row.TriggeredBy, row.PropertyId,
                row.EvaluatedCount, row.IssuedCount, row.SkippedPausedCount, row.DocumentIds));
        }
        return list.OrderByDescending(r => r.RunUtc).ToList();
    }

    public async Task<List<BillingDunningDocumentDto>> ListDunningDocumentsAsync(string? debtorId = null, string? invoiceId = null)
    {
        var list = new List<BillingDunningDocumentDto>();
        foreach (var id in (await _store.GetIndexAsync(DunningDocumentCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var doc = await _store.GetAsync<BillingDunningDocumentStorage>(DunningDocumentCollection, id);
            if (doc is null)
                continue;
            if (!string.IsNullOrWhiteSpace(debtorId) && !string.Equals(doc.DebtorId, debtorId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(invoiceId) && !string.Equals(doc.InvoiceId, invoiceId, StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(ToDunningDocumentDto(id, doc));
        }
        return list.OrderByDescending(d => d.CreatedUtc).ToList();
    }

    public async Task<BillingDunningDocumentDto?> GetDunningDocumentAsync(string id)
    {
        var doc = await _store.GetAsync<BillingDunningDocumentStorage>(DunningDocumentCollection, id);
        return doc is null ? null : ToDunningDocumentDto(id, doc);
    }

    /// <summary>Advances a single overdue open item to its next dunning level, idempotently per level and per day.</summary>
    public async Task<BillingDunningDocumentDto> AdvanceOpenItemDunningAsync(string invoiceId, string? createdBy = null)
    {
        await RecoverWriteAheadAsync();
        await EnsureGuestOpenItemForInvoiceAsync(invoiceId);
        var itemId = OpenItemId(invoiceId);
        var item = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, itemId)
            ?? throw new BillingException("Open item not found.", 404);
        var scope = string.IsNullOrWhiteSpace(item.PropertyId) ? "hotel" : BillingSequenceStore.Sanitize(item.PropertyId);
        var gate = IssueGate("dunning:" + scope);
        await gate.WaitAsync();
        try
        {
            return await RunUnitAsync("dunning-adv-" + SanitizeId(invoiceId), () => AdvanceOpenItemDunningLockedAsync(itemId, createdBy));
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<BillingDunningDocumentDto> AdvanceOpenItemDunningLockedAsync(string itemId, string? createdBy)
    {
        var item = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, itemId)
            ?? throw new BillingException("Open item not found.", 404);
        if (item.OpenAmount <= 0)
            throw new BillingException("Open item has no remaining balance.", 409);

        var asOf = AsOfDate();
        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var itemProp = string.IsNullOrWhiteSpace(item.PropertyId) ? "hotel" : BillingSequenceStore.Sanitize(item.PropertyId);
        var settings = ResolveDunningSettings(config, itemProp);
        if (!settings.Enabled)
            throw new BillingException("Dunning is disabled for this property.", 409);

        BillingDebtorStorage? debtor = null;
        if (!string.IsNullOrWhiteSpace(item.DebtorId))
            debtor = await _store.GetAsync<BillingDebtorStorage>(DebtorCollection, item.DebtorId);

        if (item.DunningPaused || (debtor?.DunningPaused ?? false))
            throw new BillingException("Dunning is paused for dispute.", 409);

        var daysOverdue = asOf.DayNumber - item.DueDate.DayNumber;
        if (daysOverdue <= 0)
            throw new BillingException("Invoice is not yet overdue.", 409);

        var levels = (settings.Levels is { Count: > 0 } ? settings.Levels : DefaultDunningLevels)
            .OrderBy(l => l.Level)
            .ToList();

        // Pick the next level strictly above the current level (must not repeat today or repeat a level)
        if (item.DunningHistory.Any(h => h.Date == asOf))
        {
            var todayEntry = item.DunningHistory.Last(h => h.Date == asOf);
            if (!string.IsNullOrWhiteSpace(todayEntry.DunningDocumentId))
            {
                var existingToday = await _store.GetAsync<BillingDunningDocumentStorage>(DunningDocumentCollection, todayEntry.DunningDocumentId);
                if (existingToday is not null)
                    return ToDunningDocumentDto(todayEntry.DunningDocumentId, existingToday);
            }
            throw new BillingException("A dunning notice was already issued for this invoice today.", 409);
        }

        var nextLevel = levels.FirstOrDefault(l => l.Level > item.DunningLevel && !item.DunningHistory.Any(h => h.Level == l.Level));
        if (nextLevel is null)
            throw new BillingException("Invoice is already at the highest dunning level.", 409);

        var chart = await _charts.CurrentAsync();
        var actor = First(createdBy, RequestActor.KnownName(_http?.HttpContext), "billing");
        var currency = item.Currency ?? debtor?.Currency ?? First(config.DefaultCurrency, config.Settings?.GetValueOrDefault("Currency"), "EUR")!;
        var payerName = item.PayerName ?? debtor?.Name;
        var payerKind = item.PayerKind ?? debtor?.Kind ?? BillingPartyKind.Guest;
        var language = item.Language ?? debtor?.Language ?? "en";

        var fee = settings.FeesEnabled && nextLevel.FeeAmount > 0 ? BillingMoney.Round(nextLevel.FeeAmount, currency) : 0m;
        var interest = settings.InterestEnabled && settings.AnnualInterestRatePercent > 0
            ? BillingMoney.Round(item.OpenAmount * (settings.AnnualInterestRatePercent / 100m) * (daysOverdue / 365m), currency)
            : 0m;
        var totalDue = BillingMoney.Round(item.OpenAmount + fee + interest, currency);

        var (_, refNumber) = await _sequences.AllocateAsync(
            itemProp,
            DunningDocumentTypeName,
            asOf.Year,
            "DUN-",
            "{prefix}{year}-{sequence:00000}");

        var doc = new BillingDunningDocumentStorage
        {
            ReferenceNumber = refNumber,
            InvoiceId = item.InvoiceId,
            InvoiceNumber = item.Number,
            DebtorId = item.DebtorId,
            PayerId = item.PayerId,
            PayerName = payerName,
            PayerKind = payerKind,
            BookingId = item.BookingId,
            Year = item.Year,
            PropertyId = itemProp,
            Level = nextLevel.Level,
            LevelName = nextLevel.Name,
            IssueDate = asOf,
            DueDate = item.DueDate,
            DaysOverdue = daysOverdue,
            OpenAmount = item.OpenAmount,
            FeeAmount = fee,
            InterestAmount = interest,
            TotalDue = totalDue,
            Currency = currency,
            Language = NormalizeLanguage(language),
            CreatedUtc = _clock.UtcNow,
            CreatedBy = actor
        };

        var docId = await _store.CreateAsync(DunningDocumentCollection, "dun-" + SanitizeId(item.InvoiceId!) + "-l" + doc.Level, doc);

        var receivableAccount = !string.IsNullOrWhiteSpace(item.DebtorId) ? chart.AccountsReceivable : chart.GuestLedger;
        if (fee > 0)
        {
            await _posting.PostBalancedAsync(
                doc.CreatedUtc,
                "billing_dunning_fee",
                $"Dunning fee ({doc.LevelName}) {doc.ReferenceNumber}",
                fee,
                receivableAccount,
                "asset",
                chart.OtherIncome,
                "revenue",
                bookingId: item.BookingId,
                payerName: doc.PayerName,
                sourceType: "billing-dunning",
                sourceId: docId + ":fee",
                createdBy: actor,
                debtorId: item.DebtorId);
            item.OpenAmount = BillingMoney.Round(item.OpenAmount + fee, currency);
        }

        if (interest > 0)
        {
            await _posting.PostBalancedAsync(
                doc.CreatedUtc,
                "billing_dunning_interest",
                $"Late interest ({doc.LevelName}) {doc.ReferenceNumber}",
                interest,
                receivableAccount,
                "asset",
                chart.OtherIncome,
                "revenue",
                bookingId: item.BookingId,
                payerName: doc.PayerName,
                sourceType: "billing-dunning",
                sourceId: docId + ":interest",
                createdBy: actor,
                debtorId: item.DebtorId);
            item.OpenAmount = BillingMoney.Round(item.OpenAmount + interest, currency);
        }

        item.DunningLevel = doc.Level;
        item.LastDunnedUtc = doc.CreatedUtc;
        item.DunningHistory.Add(new BillingDunningHistoryStorage
        {
            Level = doc.Level,
            LevelName = doc.LevelName,
            Date = asOf,
            DunningDocumentId = docId,
            ReferenceNumber = refNumber,
            FeeAmount = fee,
            InterestAmount = interest
        });
        await _store.UpdateAsync(OpenItemCollection, itemId, item);
        return ToDunningDocumentDto(docId, doc);
    }

    /// <summary>Records that a generated dunning notice was manually sent (no automatic email).</summary>
    public async Task<BillingDunningDocumentDto> RecordDunningDocumentSentAsync(string documentId, BillingDunningSentRequest request, string? actor = null)
    {
        var doc = await _store.GetAsync<BillingDunningDocumentStorage>(DunningDocumentCollection, documentId)
            ?? throw new BillingException("Dunning document not found.", 404);
        doc.SentUtc = _clock.UtcNow;
        doc.SentBy = First(actor, RequestActor.KnownName(_http?.HttpContext), "admin");
        doc.SentChannel = Blank(request.Channel) ?? "manual";
        doc.SentNote = Blank(request.Note);
        await _store.UpdateAsync(DunningDocumentCollection, documentId, doc);
        return ToDunningDocumentDto(documentId, doc);
    }

    private sealed record DunningEval(BillingDunningPreviewItemDto Preview, string Language);

    private async Task<DunningEval?> EvaluateOpenItemForDunningAsync(
        BillingOpenItemStorage item,
        SystemConfiguration config,
        string propertyId,
        DateOnly asOf)
    {
        var settings = ResolveDunningSettings(config, propertyId);
        if (!settings.Enabled)
            return null;

        var daysOverdue = asOf.DayNumber - item.DueDate.DayNumber;
        if (daysOverdue <= 0)
            return null;

        var levels = (settings.Levels is { Count: > 0 } ? settings.Levels : DefaultDunningLevels)
            .OrderBy(l => l.Level)
            .ToList();

        var dueLevel = levels.LastOrDefault(l => daysOverdue >= l.DaysOverdue);
        if (dueLevel is null)
            return null;

        BillingDebtorStorage? debtor = null;
        if (!string.IsNullOrWhiteSpace(item.DebtorId))
            debtor = await _store.GetAsync<BillingDebtorStorage>(DebtorCollection, item.DebtorId);

        var payerName = item.PayerName ?? debtor?.Name ?? "Guest";
        var payerKind = item.PayerKind ?? debtor?.Kind ?? BillingPartyKind.Guest;
        var language = item.Language ?? debtor?.Language ?? "en";
        var currency = item.Currency ?? debtor?.Currency ?? config.DefaultCurrency ?? "EUR";

        var paused = item.DunningPaused || (debtor?.DunningPaused ?? false);
        var pauseReason = item.DunningPaused ? item.DunningPauseReason : debtor?.DunningPauseReason;

        var alreadyAtOrPast = item.DunningLevel >= dueLevel.Level || item.DunningHistory.Any(h => h.Level == dueLevel.Level);
        var eligible = !paused && !alreadyAtOrPast;

        var fee = settings.FeesEnabled && dueLevel.FeeAmount > 0
            ? BillingMoney.Round(dueLevel.FeeAmount, currency)
            : 0m;
        var interest = settings.InterestEnabled && settings.AnnualInterestRatePercent > 0
            ? BillingMoney.Round(item.OpenAmount * (settings.AnnualInterestRatePercent / 100m) * (daysOverdue / 365m), currency)
            : 0m;

        var preview = new BillingDunningPreviewItemDto(
            item.InvoiceId,
            item.Number,
            item.DebtorId,
            payerName,
            payerKind,
            item.DueDate,
            daysOverdue,
            item.OpenAmount,
            item.DunningLevel,
            dueLevel.Level,
            dueLevel.Name,
            fee,
            interest,
            paused,
            pauseReason,
            eligible);

        return new DunningEval(preview, language);
    }

    private static BillingDunningSettingsDto ResolveDunningSettings(SystemConfiguration config, string propertyId)
    {
        if (config.DunningByProperty is not null
            && config.DunningByProperty.TryGetValue(propertyId, out var propSettings)
            && propSettings is not null)
            return propSettings;
        return config.Dunning ?? new BillingDunningSettingsDto(Enabled: true, FeesEnabled: false, InterestEnabled: false, AnnualInterestRatePercent: 0, Levels: null);
    }

    private async Task SyncGuestOpenItemsForDunningAsync()
    {
        foreach (var docId in (await _store.GetIndexAsync(DocumentCollection)).Values.Distinct(StringComparer.Ordinal))
            await EnsureGuestOpenItemForInvoiceAsync(docId);
    }

    private async Task EnsureGuestOpenItemForInvoiceAsync(string docId)
    {
        var doc = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, docId);
        if (doc is null || !BillingDocumentState.IsIssuedFamily(doc.State))
            return;
        if (!IsInvoiceOrFinal(doc.Type) && !IsPrepayment(doc.Type))
            return;
        if (await IsDebtorDocumentAsync(doc))
            return;

        var currency = doc.Currency ?? "EUR";
        var open = BillingMoney.Round(doc.GrossTotal - doc.PrepaidAmount - doc.CreditedAmount - doc.PaidAmount, currency);
        if (open > 0 && !string.IsNullOrWhiteSpace(doc.BookingId) && !IsPrepayment(doc.Type))
        {
            var lines = await _ledger.GetEntriesForBookingAsync(doc.BookingId, DateTime.MinValue, DateTime.MaxValue);
            var chart = await _charts.CurrentAsync();
            var totals = BookingLedgerTotals.From(lines, chart);
            var netPaid = Math.Max(0m, totals.PaymentsTotal - totals.RefundsTotal);
            open = Math.Max(0m, BillingMoney.Round(open - netPaid, currency));
        }

        var itemId = OpenItemId(docId);
        var existing = await _store.GetAsync<BillingOpenItemStorage>(OpenItemCollection, itemId);
        if (existing is not null)
        {
            // Keep open amount synced with base open plus any posted dunning fees/interest
            var dunningExtras = existing.DunningHistory.Sum(h => h.FeeAmount + h.InterestAmount);
            var syncedOpen = open <= 0 ? 0m : BillingMoney.Round(open + dunningExtras, currency);
            if (existing.OpenAmount != syncedOpen)
            {
                existing.OpenAmount = syncedOpen;
                await _store.UpdateAsync(OpenItemCollection, itemId, existing);
            }
            return;
        }

        if (open <= 0)
            return;

        var issued = DateOnly.FromDateTime(doc.IssuedUtc ?? _clock.UtcNow);
        var due = doc.DueDate ?? issued;
        await _store.PutAsync(OpenItemCollection, itemId, new BillingOpenItemStorage
        {
            InvoiceId = docId,
            DebtorId = null,
            Number = doc.Number,
            IssueDate = issued,
            DueDate = due,
            OriginalAmount = open,
            OpenAmount = open,
            BookingId = doc.BookingId,
            Year = doc.Year,
            PayerId = doc.PayerId,
            PayerName = doc.Payer?.Name ?? "Guest",
            PayerKind = doc.Payer?.Kind ?? BillingPartyKind.Guest,
            Currency = currency,
            Language = doc.Payer?.Language ?? "en",
            PropertyId = doc.PropertyId ?? "hotel"
        }, indexKey: itemId);
    }

    private static BillingDunningDocumentDto ToDunningDocumentDto(string id, BillingDunningDocumentStorage stored)
        => new(
            id,
            stored.ReferenceNumber,
            stored.InvoiceId,
            stored.InvoiceNumber,
            stored.DebtorId,
            stored.PayerId,
            stored.PayerName,
            stored.PayerKind,
            stored.BookingId,
            stored.Year,
            stored.Level,
            stored.LevelName,
            stored.IssueDate,
            stored.DueDate,
            stored.DaysOverdue,
            stored.OpenAmount,
            stored.FeeAmount,
            stored.InterestAmount,
            stored.TotalDue,
            stored.Currency,
            stored.Language,
            stored.CreatedUtc,
            stored.SentUtc,
            stored.SentBy,
            stored.SentChannel,
            stored.SentNote);
}
