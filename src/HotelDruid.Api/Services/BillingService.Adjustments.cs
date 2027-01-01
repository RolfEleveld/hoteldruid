using System.Collections.Concurrent;
using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

public sealed partial class BillingService
{
    public const string GroupCollection = "billing_groups";

    public async Task<BillingDocumentDto> CreateCreditNoteAsync(string relatedDocumentId, BillingCreditRequest request)
    {
        var related = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, relatedDocumentId)
            ?? throw new BillingException("Document not found.", 404);
        if (!BillingDocumentState.IsIssuedFamily(related.State)
            || (!IsInvoiceOrFinal(related.Type) && !IsPrepayment(related.Type)))
            throw new BillingException("A credit note needs an issued invoice or prepayment invoice.", 409);

        var snapshot = await GetIssuedSnapshotAsync(relatedDocumentId)
            ?? throw new BillingException("Issued snapshot not found.", 404);
        var remaining = snapshot.GrossTotal - related.CreditedAmount;
        if (remaining <= 0)
            throw new BillingException("This invoice is already fully credited.", 409);

        if (request.Full && request.Amount is not null)
            throw new BillingException("A partial credit sends an amount and Full false.");

        List<BillingLineStorage> lines;
        if (request.Lines is { Count: > 0 })
        {
            lines = request.Lines.Select(line => new BillingLineStorage
            {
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
                BaseGross = line.BaseGross,
                ChargeKind = line.ChargeKind,
                ChargeId = line.ChargeId
            }).ToList();
        }
        else if (request.Amount is null && request.Full)
        {
            lines = await RemainingCreditLinesAsync(relatedDocumentId, snapshot);
        }
        else
        {
            var amount = Math.Min(remaining, Math.Max(0, request.Amount.Value));
            var cityCredit = Math.Max(0, request.CityTaxAmount ?? 0);
            lines = BillingCreditMath.Partial(snapshot.Lines, amount, cityCredit, snapshot.Currency ?? "EUR");
        }

        var document = new BillingDocumentStorage
        {
            Type = BillingDocumentType.CreditNote,
            State = BillingDocumentState.Draft,
            BookingId = related.BookingId,
            Year = related.Year,
            FolioId = related.FolioId,
            PropertyId = related.PropertyId,
            FiscalYear = related.FiscalYear,
            PayerId = related.PayerId,
            PayerExplicit = true,
            RelatedDocumentId = relatedDocumentId,
            RelationType = BillingRelationType.CreditOf,
            RelatedNumber = snapshot.Number,
            Currency = related.Currency,
            BaseCurrency = related.BaseCurrency,
            ExchangeRate = related.ExchangeRate,
            CurrencyDecimals = related.CurrencyDecimals,
            CreatedUtc = _clock.UtcNow,
            Payer = snapshot.Payer,
            Seller = snapshot.Seller,
            InvoiceRecipient = snapshot.InvoiceRecipient,
            Lines = lines,
            PrepaidAmount = 0,
            ArrivalDate = snapshot.ArrivalDate,
            DepartureDate = snapshot.DepartureDate,
            GroupKey = related.GroupKey,
            BookingIds = related.BookingIds
        };
        BillingTax.StampTotals(document);
        if (document.GrossTotal - remaining > 0.009m)
            throw new BillingException("The credit note is larger than the amount still open on the invoice.");

        var id = await _store.CreateAsync(DocumentCollection, DocumentIndexName(document), document);
        return await ToDocumentDtoAsync(id, document);
    }

    public async Task<GroupFolioDto> GetGroupFolioAsync(string groupKey)
    {
        var folio = await LoadOrCreateGroupAsync(groupKey);
        return await ToGroupDtoAsync(folio);
    }

    public async Task<GroupFolioDto> SaveGroupFolioAsync(string groupKey, GroupFolioWriteDto request)
    {
        var folio = await LoadOrCreateGroupAsync(groupKey);
        if (!string.IsNullOrWhiteSpace(request.ExtrasRouting))
            folio.ExtrasRouting = GroupExtrasRouting.Normalize(request.ExtrasRouting);
        if (request.Parties is not null)
            folio.Parties = BookingParties.Normalize(request.Parties);
        if (!string.IsNullOrWhiteSpace(request.PayerId))
            folio.PayerId = request.PayerId;
        await _store.UpdateAsync(GroupCollection, GroupStoreId(groupKey), folio);
        return await ToGroupDtoAsync(folio);
    }

    public async Task<BillingDocumentDto> CreateGroupDraftAsync(GroupInvoiceRequest request)
    {
        var groupKey = GroupKeys.FromRequest(request.GroupKey, request.GroupCode, request.Channel, request.ExternalReference);
        await EnsureGroupFoliosAsync(groupKey);
        var folio = await LoadOrCreateGroupAsync(groupKey);
        var members = await GroupMembersAsync(groupKey);
        if (members.Count == 0)
            throw new BillingException("No rooms belong to this group.", 404);

        await AssertGroupInvoiceAllowedAsync(groupKey, members);

        var lead = members.FirstOrDefault(row => string.Equals(row.Id, folio.LeadBookingId, StringComparison.OrdinalIgnoreCase));
        if (lead.Booking is null)
            lead = members[0];

        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var currency = First(config.DefaultCurrency, config.Settings?.GetValueOrDefault("Currency"), "EUR")!;
        var payer = await ResolveGroupPayerAsync(folio, lead.Booking, request.PayerId);
        var extrasToGuest = GroupExtrasRouting.Normalize(folio.ExtrasRouting) == GroupExtrasRouting.Guest;
        var lines = new List<BillingLineStorage>();
        decimal prepaid = 0;
        DateOnly? arrival = null;
        DateOnly? departure = null;
        foreach (var member in members)
        {
            await EnsureBookingFoliosAsync(member.Id, member.Booking.Year);
            var room = string.IsNullOrWhiteSpace(member.Booking.RoomId)
                ? member.Id
                : (await _store.GetAsync<RoomStorageModel>("rooms", member.Booking.RoomId))?.Name ?? member.Booking.RoomId;
            var guest = await GuestNameAsync(member.Booking.ClientId);
            var dates = (member.Booking.ArrivalDate?.ToString("yyyy-MM-dd") ?? "") + "–" + (member.Booking.DepartureDate?.ToString("yyyy-MM-dd") ?? "");
            foreach (var row in await ChargesForBookingAsync(member.Id))
            {
                var billable = BillingChargeMath.RemainingBillable(row.Charge);
                if (billable <= 0 || row.Charge.Gross <= 0)
                    continue;
                var extra = string.Equals(row.Charge.ChargeKind, LedgerChargeKind.Extra, StringComparison.OrdinalIgnoreCase);
                if (extra && extrasToGuest)
                    continue;
                if (!extra && !string.Equals(row.Charge.FolioId, GroupFolioId(groupKey), StringComparison.OrdinalIgnoreCase))
                    continue;
                var line = ChargeToLine(row.Charge, row.Id, billable);
                line.Description = room + " · " + guest + " · " + dates + " · " + (line.Description ?? "Stay");
                lines.Add(line);
            }

            prepaid += await AppliedAmountAsync(member.Id, member.Booking);
            arrival = MinDate(arrival, member.Booking.ActualArrivalDate ?? member.Booking.ArrivalDate);
            departure = MaxDate(departure, member.Booking.ActualDepartureDate ?? member.Booking.DepartureDate);
        }

        var document = new BillingDocumentStorage
        {
            Type = BillingDocumentType.Invoice,
            State = BillingDocumentState.Draft,
            BookingId = lead.Id,
            Year = lead.Booking.Year,
            FolioId = GroupFolioId(groupKey),
            PropertyId = await PropertyIdAsync(lead.Booking),
            FiscalYear = lead.Booking.Year > 0 ? lead.Booking.Year : _clock.UtcNow.Year,
            PayerId = payer.Id,
            PayerExplicit = !string.IsNullOrWhiteSpace(request.PayerId) || !string.IsNullOrWhiteSpace(folio.PayerId),
            Currency = currency,
            BaseCurrency = currency,
            ExchangeRate = 1,
            CurrencyDecimals = BillingMoney.Decimals(currency),
            CreatedUtc = _clock.UtcNow,
            Payer = payer.Snapshot,
            Seller = SellerFrom(config),
            PrepaidAmount = prepaid,
            ArrivalDate = arrival,
            DepartureDate = departure,
            InvoiceRecipient = await ResolveRecipientAsync(lead.Booking, payer.Snapshot),
            GroupKey = groupKey,
            BookingIds = members.Select(row => row.Id).ToList(),
            Lines = lines
        };
        BillingTax.StampTotals(document);
        var id = await _store.CreateAsync(DocumentCollection, DocumentIndexName(document), document);
        return await ToDocumentDtoAsync(id, document);
    }

    internal async Task AfterIssueAsync(string id, BillingDocumentStorage stored)
    {
        if (string.Equals(stored.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(stored.RelatedDocumentId))
        {
            var related = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, stored.RelatedDocumentId);
            if (related is not null)
            {
                related.CreditedAmount += stored.GrossTotal;
                related.State = related.CreditedAmount + 0.009m >= related.GrossTotal
                    ? BillingDocumentState.Credited
                    : BillingDocumentState.PartiallyCredited;
                await _store.UpdateAsync(DocumentCollection, stored.RelatedDocumentId, related);
            }

            await ReleaseCreditedChargesAsync(stored);
            await ApplyDebtorCreditAsync(id, stored);
        }

        if (string.Equals(stored.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(stored.RelatedDocumentId))
            await RederiveOpenItemAsync(stored.RelatedDocumentId);
    }

    private async Task IssueCreditNoteAsync(string id, BillingDocumentStorage stored, BillingIssueRequest? request)
    {
        if (string.IsNullOrWhiteSpace(stored.RelatedDocumentId))
            throw new BillingException("A credit note needs the invoice it credits.");
        var related = await GetIssuedSnapshotAsync(stored.RelatedDocumentId)
            ?? throw new BillingException("The related invoice is not issued.", 409);
        stored.RelatedNumber = related.Number;
        stored.Payer = related.Payer;
        stored.Seller = related.Seller;
        stored.InvoiceRecipient = related.InvoiceRecipient;
        if (stored.Lines.Count == 0)
            throw new BillingException("The credit note has nothing to credit.");
        if (stored.Lines.Any(line => line.Gross < 0 || line.Net < 0 || line.Tax < 0) || stored.GrossTotal <= 0)
            throw new BillingException("A credit note gross must be greater than zero.");

        await AssertCreditAllowedAsync(stored);

        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var allocated = await _sequences.AllocateAsync(
            stored.PropertyId ?? "hotel",
            BillingDocumentType.CreditNote,
            stored.FiscalYear,
            config.BillingNumberPrefix,
            config.BillingNumberFormat);
        var clerk = First(request?.CreatedBy, RequestActor.KnownName(_http?.HttpContext), "billing");
        stored.Number = allocated.Number;
        stored.State = BillingDocumentState.Issued;
        stored.IssuedUtc = _clock.UtcNow;
        stored.IssuedBy = clerk;
        stored.IdempotencyKey = First(request?.IdempotencyKey, stored.IdempotencyKey, id);
        var snapshot = ToSnapshot(id, stored);
        if (!await _store.ExistsAsync(IssuedCollection, id))
            await _store.PutAsync(IssuedCollection, id, snapshot, indexKey: id);
        await _store.UpdateAsync(DocumentCollection, id, stored);
        await EnsurePostedAsync(id, stored);
        await AfterIssueAsync(id, stored);
    }

    private async Task<GroupFolioStorage> LoadOrCreateGroupAsync(string groupKey)
    {
        var id = GroupStoreId(groupKey);
        var stored = await _store.GetAsync<GroupFolioStorage>(GroupCollection, id);
        if (stored is not null)
            return stored;

        var members = await GroupMembersAsync(groupKey);
        var lead = members.OrderBy(row => row.Booking.ChannelRoomIndex ?? 0).ThenBy(row => row.Booking.ArrivalDate).FirstOrDefault();
        stored = new GroupFolioStorage
        {
            GroupKey = groupKey,
            GroupCode = lead.Booking?.GroupCode,
            GroupName = lead.Booking?.GroupName,
            Channel = lead.Booking?.Source,
            ExternalReference = lead.Booking?.ExternalReference,
            LeadBookingId = lead.Id,
            Year = lead.Booking?.Year ?? 0,
            ExtrasRouting = GroupExtrasRouting.Guest,
            Parties = lead.Booking?.BillingParties,
            PayerId = lead.Booking?.DefaultBillingPayerId
        };
        await _store.PutAsync(GroupCollection, id, stored, indexKey: id);
        return stored;
    }

    private async Task<GroupFolioDto> ToGroupDtoAsync(GroupFolioStorage folio)
    {
        var members = await GroupMembersAsync(folio.GroupKey ?? "");
        var rooms = new List<GroupFolioRoomDto>();
        decimal stay = 0, extras = 0, prepaid = 0, penalty = 0;
        foreach (var member in members)
        {
            var roomName = string.IsNullOrWhiteSpace(member.Booking.RoomId)
                ? null
                : (await _store.GetAsync<RoomStorageModel>("rooms", member.Booking.RoomId))?.Name;
            var stayAmount = Convert.ToDecimal(member.Booking.OriginalStayAmount ?? member.Booking.TariffTotalPrice ?? 0);
            var penaltyAmount = member.Booking.PolicyPenaltyAmount ?? 0;
            stay += Convert.ToDecimal(member.Booking.TariffTotalPrice ?? 0);
            penalty += penaltyAmount;
            prepaid += await AppliedAmountAsync(member.Id, member.Booking);
            rooms.Add(new GroupFolioRoomDto(
                member.Id,
                member.Booking.Year,
                roomName,
                await GuestNameAsync(member.Booking.ClientId),
                member.Booking.ArrivalDate,
                member.Booking.DepartureDate,
                member.Booking.Status,
                stayAmount,
                0,
                penaltyAmount,
                await HasOpenIndividualInvoiceAsync(member.Id, member.Booking.Year)));
        }

        ChannelCommissionDto? commission = null;
        try
        {
            var commissions = new ChannelCommissionService(_store, _ledger, _posting, _charts, _clock);
            commission = await commissions.GetAsync(folio.GroupKey ?? "");
        }
        catch
        {
            commission = null;
        }

        return new GroupFolioDto(
            folio.GroupKey,
            folio.GroupCode,
            folio.GroupName,
            folio.Channel,
            folio.ExternalReference,
            folio.LeadBookingId,
            folio.Year,
            GroupExtrasRouting.Normalize(folio.ExtrasRouting),
            folio.Parties?.Select(party => new BookingPartyDto(party.Role, party.ClientId, party.PayerId)).ToList(),
            rooms,
            stay,
            extras,
            0,
            prepaid,
            penalty,
            commission?.CommissionAmount ?? 0,
            commission?.Channel);
    }

    private async Task<List<(string Id, BookingStorageModel Booking)>> GroupMembersAsync(string groupKey)
    {
        var rows = new List<(string Id, BookingStorageModel Booking)>();
        foreach (var id in (await _store.GetIndexAsync("bookings")).Values.Distinct(StringComparer.Ordinal))
        {
            var booking = await _store.GetAsync<BookingStorageModel>("bookings", id);
            if (booking is null)
                continue;
            if (GroupKeys.Matches(booking, groupKey)
                || (groupKey.StartsWith("o:", StringComparison.OrdinalIgnoreCase)
                    && string.Equals((booking.Source ?? "") + ":" + (booking.ExternalReference ?? ""), groupKey[2..], StringComparison.OrdinalIgnoreCase)))
                rows.Add((id, booking));
        }

        return rows;
    }

    private static void KeepGuestExtrasOnly(BillingDocumentStorage document)
    {
        document.Lines = document.Lines.Where(line => string.Equals(line.ChargeKind, LedgerChargeKind.Extra, StringComparison.OrdinalIgnoreCase)).ToList();
        BillingTax.StampTotals(document);
    }

    private async Task<bool> HasIssuedGroupInvoiceAsync(string bookingId)
        => await FindOpenGroupInvoiceAsync(bookingId) is not null;

    private async Task<BillingDocumentStorage?> FindOpenGroupInvoiceAsync(string bookingId)
    {
        foreach (var id in (await _store.GetIndexAsync(DocumentCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var stored = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id);
            if (stored is null || string.IsNullOrWhiteSpace(stored.GroupKey))
                continue;
            if (!string.Equals(stored.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!BillingDocumentState.IsIssuedFamily(stored.State))
                continue;
            if (string.Equals(stored.State, BillingDocumentState.Credited, StringComparison.OrdinalIgnoreCase))
                continue;
            if (stored.BookingIds?.Contains(bookingId, StringComparer.OrdinalIgnoreCase) == true)
                return stored;
        }

        return null;
    }

    private async Task AssertGroupInvoiceAllowedAsync(string groupKey, List<(string Id, BookingStorageModel Booking)> members, string? exceptDocumentId = null)
    {
        foreach (var member in members)
        {
            if (await HasOpenIndividualInvoiceAsync(member.Id, member.Booking.Year)
                && !await FolioIsExtrasOnlyAsync(member.Id, member.Booking.Year))
                throw new BillingException("A room on this group already has an issued invoice. Credit that invoice first.", 409);
            var open = await FindOpenGroupInvoiceAsync(member.Id);
            if (open is null)
                continue;
            if (exceptDocumentId is not null && await SameIssuedDocumentAsync(open, exceptDocumentId))
                continue;
            throw new BillingException("This group already has an issued invoice. Credit it before issuing another.", 409);
        }
    }

    private async Task<bool> SameIssuedDocumentAsync(BillingDocumentStorage open, string documentId)
    {
        var current = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, documentId);
        return current is not null
            && string.Equals(current.GroupKey, open.GroupKey, StringComparison.OrdinalIgnoreCase)
            && string.Equals(current.State, BillingDocumentState.Draft, StringComparison.OrdinalIgnoreCase) == false
            && string.Equals(open.Number, current.Number, StringComparison.Ordinal);
    }

    private async Task<List<BillingLineStorage>> RemainingCreditLinesAsync(string invoiceId, BillingIssuedSnapshotStorage snapshot)
    {
        var credited = new List<BillingLineStorage>();
        foreach (var id in (await _store.GetIndexAsync(DocumentCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            var row = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id);
            if (row is null
                || !string.Equals(row.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase)
                || !BillingDocumentState.IsIssuedFamily(row.State)
                || !string.Equals(row.RelatedDocumentId, invoiceId, StringComparison.OrdinalIgnoreCase))
                continue;
            var issued = await GetIssuedSnapshotAsync(id);
            credited.AddRange(issued?.Lines ?? row.Lines);
        }

        return BillingCreditMath.Remaining(snapshot.Lines, credited, snapshot.Currency ?? "EUR");
    }

    internal async Task CreditPolicyReliefAsync(string bookingId, int year, string? actor)
    {
        await EnsureBookingFoliosAsync(bookingId, year);
        var charges = (await ChargesForBookingAsync(bookingId)).Where(row => row.Charge.Gross >= 0).ToList();
        var invoices = (await ListDocumentsAsync(bookingId, year))
            .Where(row => string.Equals(row.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
                && BillingDocumentState.IsIssuedFamily(row.State)
                && !string.IsNullOrWhiteSpace(row.Id))
            .ToList();

        foreach (var invoice in invoices)
        {
            var snapshot = await GetIssuedSnapshotAsync(invoice.Id!);
            if (snapshot is null)
                continue;
            var lines = new List<BillingLineDto>();
            foreach (var line in snapshot.Lines)
            {
                if (string.IsNullOrWhiteSpace(line.ChargeId))
                    continue;
                var charge = charges.FirstOrDefault(row => string.Equals(row.Id, line.ChargeId, StringComparison.OrdinalIgnoreCase));
                if (charge.Charge is null)
                    continue;
                var billed = BillingChargeMath.ActiveInvoiced(charge.Charge);
                var allowed = Math.Max(0, charge.Charge.Gross - BillingChargeMath.ClosedCredited(charge.Charge));
                var relief = billed - allowed;
                if (relief <= 0.009m)
                    continue;
                var scaled = BillingCreditMath.ScaleLine(line, Math.Min(relief, line.Gross), snapshot.Currency ?? "EUR");
                lines.Add(new BillingLineDto(
                    scaled.Description, scaled.Quantity, scaled.UnitAmount, scaled.Net, scaled.Tax, scaled.Gross,
                    scaled.TaxCategory, scaled.TaxRate, scaled.ExemptionReason, scaled.CityTax,
                    scaled.BaseNet, scaled.BaseTax, scaled.BaseGross, scaled.ChargeKind, scaled.ChargeId));
            }

            if (lines.Count == 0)
                continue;
            var draft = await CreateCreditNoteAsync(invoice.Id!, new BillingCreditRequest(Full: false, Lines: lines, Reason: "policy"));
            await IssueAsync(draft.Id!, new BillingIssueRequest(draft.Id, actor));
        }
    }

    private async Task AssertCreditAllowedAsync(BillingDocumentStorage credit)
    {
        var related = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, credit.RelatedDocumentId!)
            ?? throw new BillingException("The related invoice is not issued.", 409);
        var snapshot = await GetIssuedSnapshotAsync(credit.RelatedDocumentId!)
            ?? throw new BillingException("Issued snapshot not found.", 404);
        var issuedCredits = 0m;
        foreach (var id in (await _store.GetIndexAsync(DocumentCollection)).Values.Distinct(StringComparer.Ordinal))
        {
            if (string.Equals(id, credit.RelatedDocumentId, StringComparison.OrdinalIgnoreCase))
                continue;
            var row = await _store.GetAsync<BillingDocumentStorage>(DocumentCollection, id);
            if (row is null || !string.Equals(row.Type, BillingDocumentType.CreditNote, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!BillingDocumentState.IsIssuedFamily(row.State))
                continue;
            if (!string.Equals(row.RelatedDocumentId, credit.RelatedDocumentId, StringComparison.OrdinalIgnoreCase))
                continue;
            var issued = await GetIssuedSnapshotAsync(id);
            issuedCredits += issued?.GrossTotal ?? row.GrossTotal;
        }

        var remaining = snapshot.GrossTotal - issuedCredits;
        if (credit.GrossTotal - remaining > 0.009m)
            throw new BillingException("The credit note is larger than the amount still open on the invoice.", 409);
        _ = related;
    }

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _issueGates = new(StringComparer.OrdinalIgnoreCase);

    private SemaphoreSlim IssueGate(string propertyId)
        => _issueGates.GetOrAdd(propertyId, _ => new SemaphoreSlim(1, 1));

    private async Task<bool> HasOpenIndividualInvoiceAsync(string bookingId, int year)
    {
        var docs = await ListDocumentsAsync(bookingId, year);
        return docs.Any(row =>
            string.Equals(row.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
            && BillingDocumentState.IsIssuedFamily(row.State)
            && string.IsNullOrWhiteSpace(row.GroupKey)
            && !string.Equals(row.State, BillingDocumentState.Credited, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<(string? Id, BillingPartySnapshotStorage Snapshot)> ResolveGroupPayerAsync(
        GroupFolioStorage folio,
        BookingStorageModel lead,
        string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested))
            return await ResolveFolioPayerAsync(lead, requested);
        if (!string.IsNullOrWhiteSpace(folio.PayerId))
            return await ResolveFolioPayerAsync(lead, folio.PayerId);
        var role = folio.Parties?.FirstOrDefault(party => string.Equals(party.Role, BookingPartyRole.Payer, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(role?.PayerId))
            return await ResolveFolioPayerAsync(lead, role.PayerId);
        return await ResolveFolioPayerAsync(lead, null);
    }

    private async Task<string> GuestNameAsync(string? clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return "Guest";
        var client = await _store.GetAsync<ClientStorageModel>("clients", clientId);
        return client is null ? "Guest" : FormatName(client);
    }

    private static bool IsStayLine(string? description)
    {
        var text = description ?? "";
        return text.Contains("Stay charge", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Continued from", StringComparison.OrdinalIgnoreCase)
            || string.Equals(text, "Stay", StringComparison.OrdinalIgnoreCase);
    }

    private static BillingLineStorage CloneLine(BillingLineStorage line) => new()
    {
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
        ChargeKind = line.ChargeKind,
        ChargeId = line.ChargeId,
        BaseNet = line.BaseNet,
        BaseTax = line.BaseTax,
        BaseGross = line.BaseGross
    };

    internal static List<BillingLineStorage> ScaleLines(List<BillingLineStorage> lines, decimal originalGross, decimal targetGross, string currency)
    {
        if (originalGross <= 0)
            return [];
        var factor = targetGross / originalGross;
        return lines.Select(line =>
        {
            var net = BillingMoney.Round(line.Net * factor, currency);
            var tax = BillingMoney.Round(line.Tax * factor, currency);
            var gross = BillingMoney.Round(line.Gross * factor, currency);
            return new BillingLineStorage
            {
                Description = line.Description,
                Quantity = line.Quantity,
                UnitAmount = line.UnitAmount,
                Net = net,
                Tax = tax,
                Gross = gross,
                TaxCategory = line.TaxCategory,
                TaxRate = line.TaxRate,
                ExemptionReason = line.ExemptionReason,
                CityTax = line.CityTax,
                ChargeKind = line.ChargeKind,
                ChargeId = line.ChargeId,
                BaseNet = net,
                BaseTax = tax,
                BaseGross = gross
            };
        }).ToList();
    }

    private static string GroupStoreId(string groupKey)
        => "g" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(groupKey.ToLowerInvariant())))[..25].ToLowerInvariant().Replace('0', 'a').Replace('1', 'b').Replace('8', 'c').Replace('9', 'd');

    private static DateOnly? MinDate(DateOnly? left, DateOnly? right)
        => left is null ? right : right is null ? left : left < right ? left : right;

    private static DateOnly? MaxDate(DateOnly? left, DateOnly? right)
        => left is null ? right : right is null ? left : left > right ? left : right;
}
