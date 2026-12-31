using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

public sealed partial class BillingService
{
    public const string FolioCollection = "billing_folios";
    public const string ChargeCollection = "billing_charges";

    public async Task<List<BillingFolioDto>> ListBookingFoliosAsync(string bookingId, int year)
    {
        await EnsureBookingFoliosAsync(bookingId, year);
        return await ListFoliosAsync(folio =>
            string.Equals(folio.BookingId, bookingId, StringComparison.OrdinalIgnoreCase) && folio.Year == year);
    }

    public async Task<List<BillingFolioDto>> ListGroupFoliosAsync(string groupKey)
    {
        await EnsureGroupFoliosAsync(groupKey);
        return await ListFoliosAsync(folio => string.Equals(folio.GroupKey, groupKey, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<BillingFolioDto> CreateFolioAsync(BillingFolioWriteDto request)
    {
        if (string.IsNullOrWhiteSpace(request.PayerId))
            throw new BillingException("A folio needs a payer.");
        var payer = await _store.GetAsync<BillingPayerStorage>(PayerCollection, request.PayerId)
            ?? throw new BillingException("Payer not found.", 404);

        string? bookingId = request.BookingId;
        var year = request.Year;
        string? groupKey = string.IsNullOrWhiteSpace(request.GroupKey) ? null : request.GroupKey.Trim();
        if (!string.IsNullOrWhiteSpace(bookingId) && year > 0)
        {
            await EnsureBookingFoliosAsync(bookingId, year);
            var booking = await LoadBookingAsync(bookingId, year);
            groupKey ??= GroupKeys.For(booking);
        }
        else if (!string.IsNullOrWhiteSpace(groupKey))
        {
            await EnsureGroupFoliosAsync(groupKey);
        }
        else
        {
            throw new BillingException("A folio belongs to a booking or a group.");
        }

        var stored = new BillingFolioStorage
        {
            BookingId = bookingId,
            Year = year,
            GroupKey = groupKey,
            PayerId = request.PayerId,
            PayerKind = payer.Kind,
            Name = string.IsNullOrWhiteSpace(request.Name) ? payer.Name : request.Name.Trim(),
            IsDefault = false,
            CreatedUtc = _clock.UtcNow
        };
        var id = await _store.CreateAsync(FolioCollection, FolioIndexName(stored), stored);
        return await ToFolioDtoAsync(id, stored);
    }

    public async Task<BillingFolioDto> MoveOrSplitChargeAsync(string folioId, BillingChargeMoveRequest request)
    {
        var folio = await _store.GetAsync<BillingFolioStorage>(FolioCollection, folioId)
            ?? throw new BillingException("Folio not found.", 404);
        var propertyId = "hotel";
        if (!string.IsNullOrWhiteSpace(folio.BookingId) && folio.Year > 0)
        {
            var booking = await LoadBookingAsync(folio.BookingId, folio.Year);
            propertyId = await PropertyIdAsync(booking);
        }

        var gate = IssueGate(propertyId);
        await gate.WaitAsync();
        try
        {
            return await MoveOrSplitLockedAsync(folioId, folio, request);
        }
        finally
        {
            gate.Release();
        }
    }

    internal async Task EnsureBookingFoliosAsync(string bookingId, int year)
    {
        var booking = await LoadBookingAsync(bookingId, year);
        var groupKey = GroupKeys.For(booking);
        if (!string.IsNullOrWhiteSpace(groupKey))
            await EnsureGroupFoliosAsync(groupKey);
        else
            await EnsureStandaloneFoliosAsync(bookingId, year, booking);
        await MaterializeChargesAsync(bookingId, year, booking, groupKey);
    }

    internal async Task FillFromFolioChargesAsync(BillingDocumentStorage document)
    {
        if (string.IsNullOrWhiteSpace(document.FolioId) || string.IsNullOrWhiteSpace(document.BookingId))
            return;
        await EnsureBookingFoliosAsync(document.BookingId, document.Year);
        var charges = await ChargesForFolioAsync(document.FolioId);
        var open = charges.Where(row => string.IsNullOrWhiteSpace(row.Charge.InvoicedDocumentId)).ToList();
        if (open.Count == 0 && charges.Count == 0)
            return;

        document.Lines = open.Select(row => ChargeToLine(row.Charge, row.Id)).ToList();
        BillingTax.StampTotals(document);
    }

    internal async Task MarkFolioChargesInvoicedAsync(string documentId, BillingDocumentStorage document)
    {
        if (!string.Equals(document.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase))
            return;

        var marked = false;
        foreach (var line in document.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.ChargeId))
                continue;
            var charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, line.ChargeId);
            if (charge is null)
                continue;
            charge.InvoicedDocumentId = documentId;
            if (!string.IsNullOrWhiteSpace(document.FolioId) && await _store.ExistsAsync(FolioCollection, document.FolioId))
                charge.FolioId = document.FolioId;
            await _store.UpdateAsync(ChargeCollection, line.ChargeId, charge);
            marked = true;
        }

        if (marked)
            return;

        if (!string.IsNullOrWhiteSpace(document.BookingId) && document.Year > 0)
            await EnsureBookingFoliosAsync(document.BookingId, document.Year);

        IEnumerable<(string Id, BillingChargeStorage Charge)> charges;
        if (!string.IsNullOrWhiteSpace(document.GroupKey))
            charges = (await ChargesForGroupAsync(document.GroupKey))
                .Where(row => string.Equals(row.Charge.FolioId, GroupFolioId(document.GroupKey), StringComparison.OrdinalIgnoreCase));
        else if (!string.IsNullOrWhiteSpace(document.BookingId)
            && await HasIssuedGroupInvoiceAsync(document.BookingId))
            charges = (await ChargesForBookingAsync(document.BookingId))
                .Where(row => string.Equals(row.Charge.ChargeKind, LedgerChargeKind.Extra, StringComparison.OrdinalIgnoreCase));
        else if (!string.IsNullOrWhiteSpace(document.BookingId))
            charges = await ChargesForBookingAsync(document.BookingId);
        else
            return;

        foreach (var row in charges.Where(item => string.IsNullOrWhiteSpace(item.Charge.InvoicedDocumentId)))
        {
            row.Charge.InvoicedDocumentId = documentId;
            await _store.UpdateAsync(ChargeCollection, row.Id, row.Charge);
        }
    }

    private async Task<List<(string Id, BillingChargeStorage Charge)>> ChargesForGroupAsync(string groupKey)
    {
        var rows = new List<(string Id, BillingChargeStorage Charge)>();
        foreach (var id in (await _store.GetIndexAsync(ChargeCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var stored = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, id);
            if (stored is not null && string.Equals(stored.GroupKey, groupKey, StringComparison.OrdinalIgnoreCase))
                rows.Add((id, stored));
        }

        return rows;
    }

    internal async Task ReleaseCreditedChargesAsync(BillingDocumentStorage credit)
    {
        var released = false;
        foreach (var line in credit.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.ChargeId))
                continue;
            var charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, line.ChargeId);
            if (charge is null)
                continue;
            if (!string.Equals(charge.InvoicedDocumentId, credit.RelatedDocumentId, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(charge.InvoicedDocumentId))
                continue;
            charge.InvoicedDocumentId = null;
            await _store.UpdateAsync(ChargeCollection, line.ChargeId, charge);
            released = true;
        }

        if (released || string.IsNullOrWhiteSpace(credit.RelatedDocumentId))
            return;

        foreach (var id in (await _store.GetIndexAsync(ChargeCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, id);
            if (charge is null)
                continue;
            if (!string.Equals(charge.InvoicedDocumentId, credit.RelatedDocumentId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (credit.Lines.Count > 0
                && !credit.Lines.Any(line =>
                    string.Equals(line.ChargeKind, charge.ChargeKind, StringComparison.OrdinalIgnoreCase)
                    || (line.CityTax && charge.CityTax)))
                continue;
            charge.InvoicedDocumentId = null;
            await _store.UpdateAsync(ChargeCollection, id, charge);
        }
    }

    internal async Task<bool> FolioIsExtrasOnlyAsync(string bookingId, int year)
    {
        await EnsureBookingFoliosAsync(bookingId, year);
        var charges = await ChargesForBookingAsync(bookingId);
        var invoiced = charges.Where(row => !string.IsNullOrWhiteSpace(row.Charge.InvoicedDocumentId)).ToList();
        if (invoiced.Count == 0)
            return false;
        return invoiced.All(row => string.Equals(row.Charge.ChargeKind, LedgerChargeKind.Extra, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<BillingFolioDto> MoveOrSplitLockedAsync(string folioId, BillingFolioStorage folio, BillingChargeMoveRequest request)
    {
        if (!string.IsNullOrWhiteSpace(folio.BookingId) && folio.Year > 0)
            await EnsureBookingFoliosAsync(folio.BookingId, folio.Year);
        else if (!string.IsNullOrWhiteSpace(folio.GroupKey))
            await EnsureGroupFoliosAsync(folio.GroupKey);

        var targets = await ResolveMoveTargetsAsync(folioId, request);
        if (targets.Count == 0)
            throw new BillingException("No matching charge line is on this folio.");

        var targetFolioId = request.TargetFolioId;
        if (string.IsNullOrWhiteSpace(targetFolioId))
            throw new BillingException("A target folio is required.");
        var target = await _store.GetAsync<BillingFolioStorage>(FolioCollection, targetFolioId)
            ?? throw new BillingException("Target folio not found.", 404);
        if (!SameFolioOwner(folio, target))
            throw new BillingException("Charges can move only between folios of the same booking or group.");

        foreach (var row in targets)
        {
            var chargeId = row.Id;
            var charge = row.Charge;
            if (request.Amount is > 0 || request.Percent is > 0)
            {
                var splitId = await SplitChargeAsync(chargeId, charge, request);
                chargeId = splitId;
                charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, splitId)
                    ?? throw new BillingException("The split line was not stored.");
            }

            if (!string.IsNullOrWhiteSpace(charge.InvoicedDocumentId))
                await CreditAndReleaseChargeAsync(chargeId, charge);

            charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, chargeId) ?? charge;
            charge.FolioId = targetFolioId;
            await _store.UpdateAsync(ChargeCollection, chargeId, charge);
        }

        return await ToFolioDtoAsync(folioId, folio);
    }

    private async Task<List<(string Id, BillingChargeStorage Charge)>> ResolveMoveTargetsAsync(string folioId, BillingChargeMoveRequest request)
    {
        var rows = new List<(string Id, BillingChargeStorage Charge)>();
        if (!string.IsNullOrWhiteSpace(request.ChargeId))
        {
            var charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, request.ChargeId)
                ?? throw new BillingException("Charge line not found.", 404);
            if (!string.Equals(charge.FolioId, folioId, StringComparison.OrdinalIgnoreCase))
                throw new BillingException("That charge line is not on this folio.");
            rows.Add((request.ChargeId, charge));
            return rows;
        }

        if (string.IsNullOrWhiteSpace(request.ChargeKind))
            throw new BillingException("Move a charge by line id or by charge kind.");

        foreach (var id in (await _store.GetIndexAsync(ChargeCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, id);
            if (charge is null)
                continue;
            if (!string.Equals(charge.FolioId, folioId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(charge.ChargeKind, request.ChargeKind, StringComparison.OrdinalIgnoreCase))
                continue;
            rows.Add((id, charge));
        }

        return rows;
    }

    private async Task<string> SplitChargeAsync(string chargeId, BillingChargeStorage charge, BillingChargeMoveRequest request)
    {
        var currency = "EUR";
        decimal take;
        if (request.Percent is > 0)
        {
            if (request.Percent > 100)
                throw new BillingException("A split percent cannot exceed 100.");
            take = BillingMoney.Round(charge.Gross * request.Percent.Value / 100m, currency);
        }
        else
        {
            take = BillingMoney.Round(request.Amount ?? 0, currency);
        }

        if (take <= 0 || take >= charge.Gross)
            throw new BillingException("A split needs an amount or percent that leaves a remainder on the original line.");

        var factor = take / charge.Gross;
        var moved = CloneCharge(charge);
        moved.Net = BillingMoney.Round(charge.Net * factor, currency);
        moved.Tax = BillingMoney.Round(charge.Tax * factor, currency);
        moved.Gross = take;
        moved.UnitAmount = moved.Gross;
        moved.BaseNet = moved.Net;
        moved.BaseTax = moved.Tax;
        moved.BaseGross = moved.Gross;
        moved.SplitParentId = chargeId;
        moved.InvoicedDocumentId = charge.InvoicedDocumentId;

        charge.Net = BillingMoney.Round(charge.Net - moved.Net, currency);
        charge.Tax = BillingMoney.Round(charge.Tax - moved.Tax, currency);
        charge.Gross = BillingMoney.Round(charge.Gross - moved.Gross, currency);
        charge.UnitAmount = charge.Gross;
        charge.BaseNet = charge.Net;
        charge.BaseTax = charge.Tax;
        charge.BaseGross = charge.Gross;
        await _store.UpdateAsync(ChargeCollection, chargeId, charge);
        return await _store.CreateAsync(ChargeCollection, ChargeIndexName(moved), moved);
    }

    private async Task CreditAndReleaseChargeAsync(string chargeId, BillingChargeStorage charge)
    {
        var invoiceId = charge.InvoicedDocumentId!;
        var invoice = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, invoiceId)
            ?? throw new BillingException("The issued invoice for this line was not found.", 404);
        if (!BillingDocumentState.IsIssuedFamily(invoice.State))
            throw new BillingException("Only an issued invoice needs a credit note before a line can move.", 409);

        var snapshot = await GetIssuedSnapshotAsync(invoiceId)
            ?? throw new BillingException("Issued snapshot not found.", 404);
        var source = snapshot.Lines.FirstOrDefault(line => string.Equals(line.ChargeId, chargeId, StringComparison.OrdinalIgnoreCase))
            ?? snapshot.Lines.FirstOrDefault(line =>
                string.Equals(line.ChargeKind, charge.ChargeKind, StringComparison.OrdinalIgnoreCase)
                && Math.Abs(line.Gross - charge.Gross) < 0.02m);
        if (source is null)
            throw new BillingException("The issued invoice has no matching line to credit.");

        var remaining = snapshot.GrossTotal - invoice.CreditedAmount;
        if (source.Gross - remaining > 0.02m)
            throw new BillingException("The invoice no longer has enough open amount to credit this line.", 409);

        var credit = await CreateCreditNoteAsync(invoiceId, new BillingCreditRequest(
            Full: false,
            Amount: source.CityTax ? 0 : source.Gross,
            CityTaxAmount: source.CityTax ? source.Gross : 0,
            Lines:
            [
                new BillingLineDto(
                    source.Description, source.Quantity, source.UnitAmount, source.Net, source.Tax, source.Gross,
                    source.TaxCategory, source.TaxRate, source.ExemptionReason, source.CityTax,
                    source.BaseNet, source.BaseTax, source.BaseGross, source.ChargeKind, source.ChargeId ?? chargeId)
            ]));
        var creditStored = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, credit.Id!)
            ?? throw new BillingException("Credit note draft was not stored.");
        await IssueLockedAsync(credit.Id!, creditStored, new BillingIssueRequest(credit.Id, "folio-move"), credit.Id!);
        charge.InvoicedDocumentId = null;
        await _store.UpdateAsync(ChargeCollection, chargeId, charge);
    }

    private async Task EnsureStandaloneFoliosAsync(string bookingId, int year, BookingStorageModel booking)
    {
        var existing = await FindDefaultFolioAsync(bookingId, year, null);
        if (existing is not null)
            return;
        var payer = await ResolveFolioPayerAsync(booking, booking.DefaultBillingPayerId);
        var stored = new BillingFolioStorage
        {
            BookingId = bookingId,
            Year = year,
            PayerId = payer.Id,
            PayerKind = payer.Snapshot.Kind,
            Name = payer.Snapshot.Name ?? "Guest",
            IsDefault = true,
            CreatedUtc = _clock.UtcNow
        };
        await _store.PutAsync(FolioCollection, DefaultFolioId(bookingId), stored, indexKey: DefaultFolioId(bookingId));
    }

    private async Task EnsureGroupFoliosAsync(string groupKey)
    {
        var group = await LoadOrCreateGroupAsync(groupKey);
        var members = await GroupMembersAsync(groupKey);
        var lead = members.FirstOrDefault(row => string.Equals(row.Id, group.LeadBookingId, StringComparison.OrdinalIgnoreCase));
        if (lead.Booking is null && members.Count > 0)
            lead = members[0];
        if (lead.Booking is null)
            return;

        var groupFolioId = GroupFolioId(groupKey);
        if (!await _store.ExistsAsync(FolioCollection, groupFolioId))
        {
            var payer = await ResolveGroupPayerAsync(group, lead.Booking, group.PayerId);
            await _store.PutAsync(FolioCollection, groupFolioId, new BillingFolioStorage
            {
                BookingId = lead.Id,
                Year = lead.Booking.Year,
                GroupKey = groupKey,
                PayerId = payer.Id,
                PayerKind = payer.Snapshot.Kind,
                Name = payer.Snapshot.Name ?? "Group payer",
                IsDefault = true,
                CreatedUtc = _clock.UtcNow
            }, indexKey: groupFolioId);
        }

        foreach (var member in members)
        {
            var guestId = GuestFolioId(member.Id);
            if (!await _store.ExistsAsync(FolioCollection, guestId))
            {
                var guest = await ResolveFolioPayerAsync(member.Booking, null);
                await _store.PutAsync(FolioCollection, guestId, new BillingFolioStorage
                {
                    BookingId = member.Id,
                    Year = member.Booking.Year,
                    GroupKey = groupKey,
                    PayerId = guest.Id,
                    PayerKind = guest.Snapshot.Kind ?? BillingPartyKind.Guest,
                    Name = guest.Snapshot.Name ?? "Guest",
                    IsDefault = false,
                    CreatedUtc = _clock.UtcNow
                }, indexKey: guestId);
            }

            await MaterializeChargesAsync(member.Id, member.Booking.Year, member.Booking, groupKey);
        }
    }

    private async Task MaterializeChargesAsync(string bookingId, int year, BookingStorageModel booking, string? groupKey)
    {
        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var chart = await _charts.CurrentAsync();
        var tax = TaxPolicy.From(config.Settings);
        var currency = First(config.DefaultCurrency, config.Settings?.GetValueOrDefault("Currency"), "EUR")!;
        var lines = await BookingTransactionProjection.LoadAsync(_ledger, _ledgerIndex, bookingId, DateTime.MinValue, DateTime.MaxValue);
        var extrasToGuest = true;
        if (!string.IsNullOrWhiteSpace(groupKey))
        {
            var group = await LoadOrCreateGroupAsync(groupKey);
            extrasToGuest = GroupExtrasRouting.Normalize(group.ExtrasRouting) == GroupExtrasRouting.Guest;
        }

        foreach (var journal in lines.GroupBy(line => string.IsNullOrWhiteSpace(line.JournalId) ? line.Id ?? "" : line.JournalId))
        {
            if (string.IsNullOrWhiteSpace(journal.Key))
                continue;
            var built = BillingTax.FromLedger(journal, chart, tax, currency, currency, 1);
            var index = 0;
            foreach (var line in built.Lines)
            {
                index++;
                var chargeId = ChargeStoreId(bookingId, journal.Key, line.ChargeKind, index);
                if (await _store.ExistsAsync(ChargeCollection, chargeId))
                    continue;

                var folioId = await DefaultFolioForChargeAsync(bookingId, year, groupKey, line.ChargeKind, extrasToGuest);
                var stored = new BillingChargeStorage
                {
                    FolioId = folioId,
                    BookingId = bookingId,
                    Year = year,
                    GroupKey = groupKey,
                    JournalId = journal.Key,
                    ChargeKind = line.ChargeKind,
                    Description = line.Description,
                    Quantity = line.Quantity,
                    UnitAmount = line.UnitAmount,
                    Net = line.Net,
                    Tax = line.Tax,
                    Gross = line.Gross,
                    TaxCategory = line.TaxCategory,
                    TaxRate = line.TaxRate,
                    ExemptionReason = line.ExemptionReason,
                    CityTax = line.CityTax,
                    BaseNet = line.BaseNet,
                    BaseTax = line.BaseTax,
                    BaseGross = line.BaseGross
                };
                await _store.PutAsync(ChargeCollection, chargeId, stored, indexKey: chargeId);
            }
        }

        _ = booking;
    }

    private async Task<string> DefaultFolioForChargeAsync(string bookingId, int year, string? groupKey, string? kind, bool extrasToGuest)
    {
        if (string.IsNullOrWhiteSpace(groupKey))
            return DefaultFolioId(bookingId);
        var extra = string.Equals(kind, LedgerChargeKind.Extra, StringComparison.OrdinalIgnoreCase);
        if (extra && extrasToGuest)
            return GuestFolioId(bookingId);
        return GroupFolioId(groupKey);
    }

    private async Task<List<BillingFolioDto>> ListFoliosAsync(Func<BillingFolioStorage, bool> match)
    {
        var rows = new List<BillingFolioDto>();
        foreach (var id in (await _store.GetIndexAsync(FolioCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var stored = await _store.GetAsync<BillingFolioStorage>(FolioCollection, id);
            if (stored is null || !match(stored))
                continue;
            rows.Add(await ToFolioDtoAsync(id, stored));
        }

        return rows.OrderByDescending(row => row.IsDefault).ThenBy(row => row.Name).ToList();
    }

    private async Task<BillingFolioDto> ToFolioDtoAsync(string id, BillingFolioStorage stored)
    {
        var charges = await ChargesForFolioAsync(id);
        return new BillingFolioDto(
            id,
            stored.BookingId,
            stored.Year,
            stored.GroupKey,
            stored.PayerId,
            stored.PayerKind,
            stored.Name,
            stored.IsDefault,
            charges.Sum(row => row.Charge.Gross),
            charges.Where(row => string.IsNullOrWhiteSpace(row.Charge.InvoicedDocumentId)).Sum(row => row.Charge.Gross),
            charges.Select(row => ToChargeDto(row.Id, row.Charge)).ToList());
    }

    private async Task<List<(string Id, BillingChargeStorage Charge)>> ChargesForFolioAsync(string folioId)
    {
        var rows = new List<(string Id, BillingChargeStorage Charge)>();
        foreach (var id in (await _store.GetIndexAsync(ChargeCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var stored = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, id);
            if (stored is not null && string.Equals(stored.FolioId, folioId, StringComparison.OrdinalIgnoreCase))
                rows.Add((id, stored));
        }

        return rows;
    }

    internal async Task<List<(string Id, BillingChargeStorage Charge)>> ChargesForBookingAsync(string bookingId)
    {
        var rows = new List<(string Id, BillingChargeStorage Charge)>();
        foreach (var id in (await _store.GetIndexAsync(ChargeCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var stored = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, id);
            if (stored is not null && string.Equals(stored.BookingId, bookingId, StringComparison.OrdinalIgnoreCase))
                rows.Add((id, stored));
        }

        return rows;
    }

    private async Task<BillingFolioStorage?> FindDefaultFolioAsync(string bookingId, int year, string? groupKey)
    {
        if (!string.IsNullOrWhiteSpace(groupKey))
            return await _store.GetAsync<BillingFolioStorage>(FolioCollection, GroupFolioId(groupKey));
        return await _store.GetAsync<BillingFolioStorage>(FolioCollection, DefaultFolioId(bookingId));
    }

    private static BillingLineStorage ChargeToLine(BillingChargeStorage charge, string chargeId) => new()
    {
        Description = charge.Description,
        Quantity = charge.Quantity,
        UnitAmount = charge.UnitAmount,
        Net = charge.Net,
        Tax = charge.Tax,
        Gross = charge.Gross,
        TaxCategory = charge.TaxCategory,
        TaxRate = charge.TaxRate,
        ExemptionReason = charge.ExemptionReason,
        CityTax = charge.CityTax,
        BaseNet = charge.BaseNet,
        BaseTax = charge.BaseTax,
        BaseGross = charge.BaseGross,
        ChargeKind = charge.ChargeKind,
        ChargeId = chargeId
    };

    private static BillingChargeDto ToChargeDto(string id, BillingChargeStorage charge) => new(
        id, charge.FolioId, charge.BookingId, charge.JournalId, charge.ChargeKind, charge.Description,
        charge.Net, charge.Tax, charge.Gross, charge.TaxRate, charge.CityTax, charge.InvoicedDocumentId, charge.SplitParentId);

    private static BillingChargeStorage CloneCharge(BillingChargeStorage charge) => new()
    {
        FolioId = charge.FolioId,
        BookingId = charge.BookingId,
        Year = charge.Year,
        GroupKey = charge.GroupKey,
        JournalId = charge.JournalId,
        ChargeKind = charge.ChargeKind,
        Description = charge.Description,
        Quantity = charge.Quantity,
        UnitAmount = charge.UnitAmount,
        Net = charge.Net,
        Tax = charge.Tax,
        Gross = charge.Gross,
        TaxCategory = charge.TaxCategory,
        TaxRate = charge.TaxRate,
        ExemptionReason = charge.ExemptionReason,
        CityTax = charge.CityTax,
        BaseNet = charge.BaseNet,
        BaseTax = charge.BaseTax,
        BaseGross = charge.BaseGross,
        InvoicedDocumentId = charge.InvoicedDocumentId,
        SplitParentId = charge.SplitParentId
    };

    private static bool SameFolioOwner(BillingFolioStorage left, BillingFolioStorage right)
    {
        if (!string.IsNullOrWhiteSpace(left.GroupKey) || !string.IsNullOrWhiteSpace(right.GroupKey))
            return string.Equals(left.GroupKey, right.GroupKey, StringComparison.OrdinalIgnoreCase);
        return string.Equals(left.BookingId, right.BookingId, StringComparison.OrdinalIgnoreCase) && left.Year == right.Year;
    }

    internal static string DefaultFolioId(string bookingId) => "fb" + SanitizeId(bookingId);
    internal static string GuestFolioId(string bookingId) => "fg" + SanitizeId(bookingId);
    internal static string GroupFolioId(string groupKey) => "fp" + SanitizeId(groupKey);

    private static string ChargeStoreId(string bookingId, string journalId, string? kind, int index)
        => "c" + SanitizeId(bookingId + journalId + (kind ?? "") + index);

    private static string SanitizeId(string value)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value.ToLowerInvariant())));
        return hash[..25].ToLowerInvariant().Replace('0', 'a').Replace('1', 'b').Replace('8', 'c').Replace('9', 'd');
    }

    private static string FolioIndexName(BillingFolioStorage stored)
        => $"{stored.Year}_{stored.BookingId ?? stored.GroupKey}_{Guid.NewGuid():N}";

    private static string ChargeIndexName(BillingChargeStorage stored)
        => $"{stored.BookingId}_{stored.JournalId}_{Guid.NewGuid():N}";
}
