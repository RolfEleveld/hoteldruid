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

        await RecoverWriteAheadAsync();
        var gate = IssueGate(propertyId);
        await gate.WaitAsync();
        try
        {
            return await RunUnitAsync(propertyId, () => MoveOrSplitLockedAsync(folioId, folio, request));
        }
        finally
        {
            gate.Release();
        }
    }

    internal async Task EnsurePolicyChargesAsync(string bookingId, int year)
        => await EnsureBookingFoliosAsync(bookingId, year);

    internal async Task SyncChargesIfPresentAsync(string bookingId, int year)
    {
        var existing = await ChargesForBookingAsync(bookingId);
        if (existing.Count == 0)
            return;
        await EnsureBookingFoliosAsync(bookingId, year);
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
        if (string.IsNullOrWhiteSpace(document.GroupKey))
            charges = charges.Where(row => string.Equals(row.Charge.BookingId, document.BookingId, StringComparison.OrdinalIgnoreCase)).ToList();
        var open = charges.Where(row => BillingChargeMath.RemainingBillable(row.Charge) > 0).ToList();
        document.Lines = open.Select(row => ChargeToLine(row.Charge, row.Id, BillingChargeMath.RemainingBillable(row.Charge))).ToList();
        BillingTax.StampTotals(document);
    }

    internal async Task MarkFolioChargesInvoicedAsync(string documentId, BillingDocumentStorage document)
    {
        if (!IsInvoiceOrFinal(document.Type))
            return;

        var marked = false;
        foreach (var line in document.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.ChargeId)
                || string.Equals(line.ChargeKind, LedgerChargeKind.PrepaymentDeduction, StringComparison.OrdinalIgnoreCase))
                continue;
            var charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, line.ChargeId);
            if (charge is null)
                continue;
            BillingChargeMath.StampInvoice(charge, documentId, document.Lines.IndexOf(line) + 1, line.Gross);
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

        var lineNumber = 0;
        foreach (var row in charges.Where(item => BillingChargeMath.RemainingBillable(item.Charge) > 0))
        {
            lineNumber++;
            BillingChargeMath.StampInvoice(row.Charge, documentId, lineNumber, BillingChargeMath.RemainingBillable(row.Charge));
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
        if (string.IsNullOrWhiteSpace(credit.RelatedDocumentId))
            return;

        var applied = false;
        foreach (var line in credit.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.ChargeId))
                continue;
            var charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, line.ChargeId);
            if (charge is null)
                continue;
            BillingChargeMath.ApplyCredit(charge, credit.RelatedDocumentId, line.Gross);
            await _store.UpdateAsync(ChargeCollection, line.ChargeId, charge);
            applied = true;
        }

        if (applied)
            return;

        foreach (var id in (await _store.GetIndexAsync(ChargeCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, id);
            if (charge is null)
                continue;
            BillingChargeMath.Normalize(charge);
            if (!charge.Allocations.Any(row => string.Equals(row.DocumentId, credit.RelatedDocumentId, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (credit.Lines.Count > 0
                && !credit.Lines.Any(line =>
                    string.Equals(line.ChargeKind, charge.ChargeKind, StringComparison.OrdinalIgnoreCase)
                    || (line.CityTax && charge.CityTax)))
                continue;
            var share = credit.Lines.Where(line =>
                string.Equals(line.ChargeKind, charge.ChargeKind, StringComparison.OrdinalIgnoreCase)
                || (line.CityTax && charge.CityTax)).Sum(line => line.Gross);
            BillingChargeMath.ApplyCredit(charge, credit.RelatedDocumentId, share > 0 ? share : charge.Gross);
            await _store.UpdateAsync(ChargeCollection, id, charge);
        }
    }

    internal async Task<bool> FolioIsExtrasOnlyAsync(string bookingId, int year)
    {
        await EnsureBookingFoliosAsync(bookingId, year);
        var charges = await ChargesForBookingAsync(bookingId);
        var invoiced = charges.Where(row => BillingChargeMath.ActiveInvoiced(row.Charge) > 0).ToList();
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

        var splitting = request.Amount is > 0 || request.Percent is > 0;
        foreach (var row in targets)
            ValidateMove(row.Charge, request, splitting);

        var intent = await BeginChargeIntentAsync(folio, targets);
        try
        {
            foreach (var row in targets)
            {
                var chargeId = row.Id;
                var charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, chargeId) ?? row.Charge;
                if (splitting && BillingChargeMath.ActiveInvoiced(charge) > 0)
                {
                    var take = SplitAmount(charge, request);
                    await CreditAndReleaseChargeAsync(chargeId, charge, take, reopen: false);
                    charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, chargeId) ?? charge;
                    var splitId = await SplitChargeAsync(chargeId, charge, request, invoicedSplit: true);
                    chargeId = splitId;
                    charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, splitId)
                        ?? throw new BillingException("The split line was not stored.");
                }
                else if (splitting)
                {
                    var splitId = await SplitChargeAsync(chargeId, charge, request, invoicedSplit: false);
                    chargeId = splitId;
                    charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, splitId)
                        ?? throw new BillingException("The split line was not stored.");
                }
                else if (BillingChargeMath.ActiveInvoiced(charge) > 0)
                {
                    var reopenAmount = BillingChargeMath.ActiveInvoiced(charge);
                    await CreditAndReleaseChargeAsync(chargeId, charge, reopenAmount, reopen: true);
                    charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, chargeId) ?? charge;
                }

                charge.FolioId = targetFolioId;
                await _store.UpdateAsync(ChargeCollection, chargeId, charge);
            }

            if (intent is not null && _ahead is not null)
                await _ahead.CommitAsync(intent);
        }
        catch
        {
            if (intent is not null && _ahead is not null)
                await _ahead.RecoverAsync(_store);
            throw;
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

    private static void ValidateMove(BillingChargeStorage charge, BillingChargeMoveRequest request, bool splitting)
    {
        if (charge.Gross <= 0)
            throw new BillingException("A charge line must be greater than zero.");
        if (!splitting)
            return;
        _ = SplitAmount(charge, request);
    }

    private static decimal SplitAmount(BillingChargeStorage charge, BillingChargeMoveRequest request)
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
        return take;
    }

    private async Task<BillingIntent?> BeginChargeIntentAsync(BillingFolioStorage folio, List<(string Id, BillingChargeStorage Charge)> targets)
    {
        if (_ahead is null)
            return null;
        var before = new List<BillingIntentImage>();
        foreach (var row in targets)
            before.Add(await _ahead.CaptureAsync<BillingChargeStorage>(_store, ChargeCollection, row.Id));
        var propertyId = "hotel";
        if (!string.IsNullOrWhiteSpace(folio.BookingId) && folio.Year > 0)
            propertyId = await PropertyIdAsync(await LoadBookingAsync(folio.BookingId, folio.Year));
        return await _ahead.BeginAsync(propertyId, "move", before);
    }

    private async Task<string> SplitChargeAsync(string chargeId, BillingChargeStorage charge, BillingChargeMoveRequest request, bool invoicedSplit)
    {
        var currency = "EUR";
        var take = SplitAmount(charge, request);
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
        moved.InvoicedDocumentId = null;
        moved.Allocations = [];
        if (invoicedSplit)
        {
            foreach (var row in charge.Allocations.Where(item => !item.Reopened))
            {
                row.InvoicedGross = BillingMoney.Round(Math.Max(0, row.InvoicedGross - take), currency);
                if (row.CreditedGross > row.InvoicedGross)
                    row.CreditedGross = row.InvoicedGross;
            }
        }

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

    private async Task CreditAndReleaseChargeAsync(string chargeId, BillingChargeStorage charge, decimal amount, bool reopen)
    {
        var invoiceId = BillingChargeMath.ActiveDocumentId(charge)
            ?? throw new BillingException("The issued invoice for this line was not found.", 404);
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

        var creditGross = BillingMoney.Round(amount, snapshot.Currency ?? "EUR");
        if (creditGross <= 0 || creditGross - source.Gross > 0.02m)
            throw new BillingException("The credit amount does not match the invoiced line.", 409);
        var remaining = snapshot.GrossTotal - invoice.CreditedAmount;
        if (creditGross - remaining > 0.02m)
            throw new BillingException("The invoice no longer has enough open amount to credit this line.", 409);

        var factor = source.Gross == 0 ? 0 : creditGross / source.Gross;
        var creditNet = BillingMoney.Round(source.Net * factor, snapshot.Currency ?? "EUR");
        var creditTax = BillingMoney.Round(creditGross - creditNet, snapshot.Currency ?? "EUR");
        if (creditGross == source.Gross)
        {
            creditNet = source.Net;
            creditTax = source.Tax;
        }

        var credit = await CreateCreditNoteAsync(invoiceId, new BillingCreditRequest(
            Full: false,
            Amount: source.CityTax ? 0 : creditGross,
            CityTaxAmount: source.CityTax ? creditGross : 0,
            Lines:
            [
                new BillingLineDto(
                    source.Description, source.Quantity, creditGross, creditNet, creditTax, creditGross,
                    source.TaxCategory, source.TaxRate, source.ExemptionReason, source.CityTax,
                    creditNet, creditTax, creditGross, source.ChargeKind, source.ChargeId ?? chargeId)
            ]));
        var creditStored = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, credit.Id!)
            ?? throw new BillingException("Credit note draft was not stored.");
        await IssueLockedAsync(credit.Id!, creditStored, new BillingIssueRequest(credit.Id, "folio-move"), credit.Id!);
        charge = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, chargeId) ?? charge;
        if (reopen)
            BillingChargeMath.Reopen(charge, amount);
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

        var reductions = new List<(string ChargeId, BillingLineStorage Line)>();
        foreach (var journal in lines.Where(IsOriginatingCharge).GroupBy(line => string.IsNullOrWhiteSpace(line.JournalId) ? line.Id ?? "" : line.JournalId))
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
                if (line.Gross < 0)
                {
                    reductions.Add((chargeId, line));
                    continue;
                }
                if (line.Gross == 0)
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

        foreach (var reduction in reductions)
        {
            await ApplyChargeReductionAsync(bookingId, reduction.Line);
            await _store.PutAsync(ChargeCollection, reduction.ChargeId, new BillingChargeStorage
            {
                FolioId = await DefaultFolioForChargeAsync(bookingId, year, groupKey, reduction.Line.ChargeKind, extrasToGuest),
                BookingId = bookingId,
                Year = year,
                GroupKey = groupKey,
                JournalId = reduction.ChargeId,
                ChargeKind = reduction.Line.ChargeKind,
                Description = reduction.Line.Description,
                Gross = 0,
                Net = 0,
                Tax = 0
            }, indexKey: reduction.ChargeId);
        }

        _ = booking;
    }

    private static bool IsOriginatingCharge(LedgerEntry line)
    {
        if (string.Equals(line.SourceType, "billing-document", StringComparison.OrdinalIgnoreCase))
            return false;
        var type = line.EntryType ?? "";
        if (type.Contains("billing_invoice", StringComparison.OrdinalIgnoreCase)
            || type.Contains("billing_credit", StringComparison.OrdinalIgnoreCase)
            || type.Contains("payment", StringComparison.OrdinalIgnoreCase)
            || type.Contains("allocation", StringComparison.OrdinalIgnoreCase)
            || type.Contains("deposit", StringComparison.OrdinalIgnoreCase)
            || type.Contains("refund", StringComparison.OrdinalIgnoreCase))
            return false;

        var kind = string.IsNullOrWhiteSpace(line.ChargeKind) ? LedgerChargeKind.FromEntryType(type) : line.ChargeKind;
        return kind is LedgerChargeKind.Stay or LedgerChargeKind.Extra or LedgerChargeKind.CityTax or LedgerChargeKind.Adjustment
            || type.Contains("stay_charge", StringComparison.OrdinalIgnoreCase)
            || type.Contains("extra", StringComparison.OrdinalIgnoreCase)
            || type.Contains("city_tax", StringComparison.OrdinalIgnoreCase)
            || type.Contains("policy_adjustment", StringComparison.OrdinalIgnoreCase)
            || type.Contains("penalty", StringComparison.OrdinalIgnoreCase);
    }

    private async Task ApplyChargeReductionAsync(string bookingId, BillingLineStorage line)
    {
        var charges = (await ChargesForBookingAsync(bookingId))
            .Where(row => row.Charge.Gross > 0)
            .ToList();
        var city = line.CityTax || string.Equals(line.ChargeKind, LedgerChargeKind.CityTax, StringComparison.OrdinalIgnoreCase);
        var targets = city
            ? charges.Where(row => row.Charge.CityTax || string.Equals(row.Charge.ChargeKind, LedgerChargeKind.CityTax, StringComparison.OrdinalIgnoreCase)).ToList()
            : charges.Where(row => string.Equals(row.Charge.ChargeKind, LedgerChargeKind.Stay, StringComparison.OrdinalIgnoreCase)
                || string.Equals(row.Charge.ChargeKind, LedgerChargeKind.Adjustment, StringComparison.OrdinalIgnoreCase)).ToList();
        if (targets.Count == 0)
            return;

        var currency = "EUR";
        var reliefGross = Math.Abs(line.Gross);
        var reliefNet = Math.Abs(line.Net);
        var reliefTax = Math.Abs(line.Tax);
        var basis = targets.Sum(row => row.Charge.Gross);
        if (basis <= 0)
            return;

        var leftGross = reliefGross;
        var leftNet = reliefNet;
        var leftTax = reliefTax;
        for (var i = 0; i < targets.Count; i++)
        {
            var charge = targets[i].Charge;
            var last = i == targets.Count - 1;
            var takeGross = last ? leftGross : BillingMoney.Round(reliefGross * charge.Gross / basis, currency);
            var takeNet = last ? leftNet : BillingMoney.Round(reliefNet * charge.Gross / basis, currency);
            var takeTax = last ? leftTax : BillingMoney.Round(takeGross - takeNet, currency);
            takeGross = Math.Min(takeGross, charge.Gross);
            takeNet = Math.Min(takeNet, charge.Net);
            takeTax = Math.Min(takeTax, charge.Tax);
            charge.Gross = BillingMoney.Round(charge.Gross - takeGross, currency);
            charge.Net = BillingMoney.Round(charge.Net - takeNet, currency);
            charge.Tax = BillingMoney.Round(charge.Tax - takeTax, currency);
            if (charge.Gross < 0 || charge.Net < 0 || charge.Tax < 0)
                throw new BillingException("A charge line cannot become negative.");
            charge.UnitAmount = charge.Gross;
            charge.BaseGross = charge.Gross;
            charge.BaseNet = charge.Net;
            charge.BaseTax = charge.Tax;
            await _store.UpdateAsync(ChargeCollection, targets[i].Id, charge);
            leftGross -= takeGross;
            leftNet -= takeNet;
            leftTax -= takeTax;
        }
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
            charges.Sum(row => BillingChargeMath.RemainingBillable(row.Charge)),
            charges.Select(row => ToChargeDto(row.Id, row.Charge)).ToList());
    }

    private async Task<List<(string Id, BillingChargeStorage Charge)>> ChargesForFolioAsync(string folioId)
    {
        var rows = new List<(string Id, BillingChargeStorage Charge)>();
        foreach (var id in (await _store.GetIndexAsync(ChargeCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var stored = await _store.GetAsync<BillingChargeStorage>(ChargeCollection, id);
            if (stored is not null && stored.Gross > 0 && string.Equals(stored.FolioId, folioId, StringComparison.OrdinalIgnoreCase))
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

    private static BillingLineStorage ChargeToLine(BillingChargeStorage charge, string chargeId, decimal? billable = null)
    {
        var gross = billable ?? charge.Gross;
        var factor = charge.Gross == 0 ? 0 : gross / charge.Gross;
        var net = gross == charge.Gross ? charge.Net : BillingMoney.Round(charge.Net * factor, "EUR");
        var tax = gross == charge.Gross ? charge.Tax : BillingMoney.Round(gross - net, "EUR");
        return new BillingLineStorage
        {
            Description = charge.Description,
            Quantity = charge.Quantity,
            UnitAmount = gross,
            Net = net,
            Tax = tax,
            Gross = gross,
            TaxCategory = charge.TaxCategory,
            TaxRate = charge.TaxRate,
            ExemptionReason = charge.ExemptionReason,
            CityTax = charge.CityTax,
            BaseNet = net,
            BaseTax = tax,
            BaseGross = gross,
            ChargeKind = charge.ChargeKind,
            ChargeId = chargeId
        };
    }

    private static BillingChargeDto ToChargeDto(string id, BillingChargeStorage charge) => new(
        id, charge.FolioId, charge.BookingId, charge.JournalId, charge.ChargeKind, charge.Description,
        charge.Net, charge.Tax, charge.Gross, charge.TaxRate, charge.CityTax, BillingChargeMath.ActiveDocumentId(charge), charge.SplitParentId);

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
        SplitParentId = charge.SplitParentId,
        Allocations = charge.Allocations?.Select(row => new BillingChargeAllocationStorage
        {
            DocumentId = row.DocumentId,
            Line = row.Line,
            InvoicedGross = row.InvoicedGross,
            CreditedGross = row.CreditedGross,
            Reopened = row.Reopened
        }).ToList() ?? []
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
