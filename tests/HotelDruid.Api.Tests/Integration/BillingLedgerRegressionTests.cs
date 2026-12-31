using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
public sealed class BillingLedgerRegressionTests : IAsyncLifetime
{
    private static readonly DateTime FixedNow = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;
    private string _taxPricing = "Exclusive";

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

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task Moving_an_invoiced_stay_posts_the_credit_note_amounts(string taxPricing)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync();
        var folios = await FoliosAsync(stay);
        var guest = Assert.Single(folios);
        var room = guest.Charges!.Single(charge => charge.ChargeKind == LedgerChargeKind.Stay);
        if (taxPricing == "Exclusive")
        {
            Assert.Equal(200.00m, room.Net);
            Assert.Equal(20.00m, room.Tax);
            Assert.Equal(220.00m, room.Gross);
        }

        var draft = await DraftAsync(stay, guest.Id);
        var issued = await IssueAsync(draft.Id!);
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company, Name: "Move Co", Currency: "EUR"));
        var target = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(
            stay.BookingId, stay.Year, PayerId: company.Id, Name: "Move Co"));
        var moved = await _client.PostAsJsonAsync($"/api/billing/folios/{guest.Id}/move", new BillingChargeMoveRequest(
            TargetFolioId: target.Id, ChargeId: room.Id));
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());

        var docs = await DocumentsAsync(stay);
        var credit = Assert.Single(docs, row => row.Type == BillingDocumentType.CreditNote && BillingDocumentState.IsIssuedFamily(row.State));
        Assert.Equal(room.Net, credit.Lines!.Where(line => !line.CityTax).Sum(line => line.Net));
        Assert.Equal(room.Tax, credit.TaxTotal);
        Assert.Equal(room.Gross, credit.GrossTotal);

        var ledger = await LedgerAsync(stay);
        var reversed = ledger.Where(line => string.Equals(line.EntryType, "billing_credit_note", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(room.Gross, reversed.Where(line => line.AccountCode is "1200" or "1210").Sum(line => line.Credit - line.Debit));
        Assert.Equal(room.Net, reversed.Where(line => line.AccountCode == "4100").Sum(line => line.Debit - line.Credit));
        Assert.Equal(room.Tax, reversed.Where(line => line.AccountCode == "2300").Sum(line => line.Debit - line.Credit));
        Assert.DoesNotContain(docs, row => row.GrossTotal < 0);
        _ = issued;
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task A_partial_credit_does_not_reopen_the_stay_for_another_invoice(string taxPricing)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync();
        var guest = Assert.Single(await FoliosAsync(stay));
        var room = guest.Charges!.Single(charge => charge.ChargeKind == LedgerChargeKind.Stay);
        var issued = await IssueAsync((await DraftAsync(stay, guest.Id)).Id!);

        var creditDraft = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{issued.Id}/credit", new BillingCreditRequest(Full: false, Amount: 22.00m));
        var credit = await IssueAsync(creditDraft.Id!);
        Assert.Equal(22.00m, credit.GrossTotal);

        var again = await _client.PostAsJsonAsync("/api/billing/documents/draft", new BillingDraftRequest(
            stay.BookingId, stay.Year, Type: BillingDocumentType.Invoice, FolioId: guest.Id));
        if (again.IsSuccessStatusCode)
        {
            var draft = await again.Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
            Assert.DoesNotContain(draft!.Lines!, line => line.ChargeId == room.Id);
            Assert.NotEqual(195.80m, draft.GrossTotal);
        }
        else
        {
            Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        }

        var docs = await DocumentsAsync(stay);
        Assert.DoesNotContain(docs, row => row.Type == BillingDocumentType.Invoice && row.State == BillingDocumentState.Draft && row.GrossTotal == 195.80m);
        Assert.DoesNotContain(docs, row => row.GrossTotal < 0);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task A_rejected_split_of_an_invoiced_charge_leaves_the_folio_unchanged(string taxPricing)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync();
        var guest = Assert.Single(await FoliosAsync(stay));
        var room = guest.Charges!.Single(charge => charge.ChargeKind == LedgerChargeKind.Stay);
        await IssueAsync((await DraftAsync(stay, guest.Id)).Id!);
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company, Name: "Split Co", Currency: "EUR"));
        var target = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(
            stay.BookingId, stay.Year, PayerId: company.Id, Name: "Split Co"));

        var before = await FoliosAsync(stay);
        var rejected = await _client.PostAsJsonAsync($"/api/billing/folios/{guest.Id}/move", new BillingChargeMoveRequest(
            TargetFolioId: target.Id, ChargeId: room.Id, Amount: room.Gross));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        var after = await FoliosAsync(stay);
        Assert.Equal(before.Sum(folio => folio.Charges!.Count), after.Sum(folio => folio.Charges!.Count));
        Assert.Equal(room.Gross, after.SelectMany(folio => folio.Charges!).Single(charge => charge.Id == room.Id).Gross);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task A_default_invoice_does_not_bill_charges_already_moved_to_a_company_folio(string taxPricing)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync();
        var guest = Assert.Single(await FoliosAsync(stay));
        var room = guest.Charges!.Single(charge => charge.ChargeKind == LedgerChargeKind.Stay);
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company, Name: "Default Co", Currency: "EUR"));
        var companyFolio = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(
            stay.BookingId, stay.Year, PayerId: company.Id, Name: "Default Co"));
        var moved = await _client.PostAsJsonAsync($"/api/billing/folios/{guest.Id}/move", new BillingChargeMoveRequest(
            TargetFolioId: companyFolio.Id, ChargeId: room.Id));
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());

        var companyIssued = await IssueAsync((await DraftAsync(stay, companyFolio.Id)).Id!);
        Assert.Equal(room.Gross, companyIssued.GrossTotal);
        if (taxPricing == "Exclusive")
            Assert.Equal(220.00m, companyIssued.GrossTotal);

        var guestIssued = await IssueAsync((await PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(
            stay.BookingId, stay.Year, Type: BillingDocumentType.Invoice))).Id!);
        Assert.DoesNotContain(guestIssued.Lines!, line => line.ChargeKind == LedgerChargeKind.Stay);
        Assert.NotEqual(companyIssued.GrossTotal + guestIssued.GrossTotal, guest.ChargeTotal + companyIssued.GrossTotal);
        if (taxPricing == "Exclusive")
        {
            Assert.Equal(66.00m, guestIssued.GrossTotal);
            Assert.NotEqual(506.00m, companyIssued.GrossTotal + guestIssued.GrossTotal);
        }

        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task Moving_a_partially_credited_stay_rebills_only_the_credited_back_amount(string taxPricing)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync();
        var guest = Assert.Single(await FoliosAsync(stay));
        var room = guest.Charges!.Single(charge => charge.ChargeKind == LedgerChargeKind.Stay);
        var issued = await IssueAsync((await DraftAsync(stay, guest.Id)).Id!);
        var credit = await IssueAsync((await PostAsync<BillingDocumentDto>($"/api/billing/documents/{issued.Id}/credit", new BillingCreditRequest(Full: false, Amount: 22.00m))).Id!);
        Assert.Equal(22.00m, credit.GrossTotal);

        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(Kind: BillingPartyKind.Company, Name: "Partial Co", Currency: "EUR"));
        var target = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(stay.BookingId, stay.Year, PayerId: company.Id, Name: "Partial Co"));
        var moved = await _client.PostAsJsonAsync($"/api/billing/folios/{guest.Id}/move", new BillingChargeMoveRequest(TargetFolioId: target.Id, ChargeId: room.Id));
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());

        var rebilled = await IssueAsync((await DraftAsync(stay, target.Id)).Id!);
        Assert.Equal(room.Gross - 22.00m, rebilled.GrossTotal);
        if (taxPricing == "Exclusive")
            Assert.Equal(198.00m, rebilled.GrossTotal);

        var movedBack = await _client.PostAsJsonAsync($"/api/billing/folios/{target.Id}/move", new BillingChargeMoveRequest(TargetFolioId: guest.Id, ChargeId: room.Id));
        Assert.True(movedBack.IsSuccessStatusCode, await movedBack.Content.ReadAsStringAsync());
        var rebilledBack = await IssueAsync((await DraftAsync(stay, guest.Id)).Id!);
        Assert.Equal(room.Gross - 22.00m, rebilledBack.GrossTotal);
        if (taxPricing == "Exclusive")
            Assert.Equal(198.00m, rebilledBack.GrossTotal);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task A_full_credit_after_a_partial_credit_takes_the_remaining_open_amount(string taxPricing)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync();
        var guest = Assert.Single(await FoliosAsync(stay));
        var issued = await IssueAsync((await DraftAsync(stay, guest.Id)).Id!);
        await IssueAsync((await PostAsync<BillingDocumentDto>($"/api/billing/documents/{issued.Id}/credit", new BillingCreditRequest(Full: false, Amount: 22.00m))).Id!);
        var full = await IssueAsync((await PostAsync<BillingDocumentDto>($"/api/billing/documents/{issued.Id}/credit", new BillingCreditRequest(Full: true))).Id!);
        Assert.Equal(issued.GrossTotal - 22.00m, full.GrossTotal);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task A_company_folio_draft_without_a_payer_id_still_bills_the_company(string taxPricing)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync();
        var guest = Assert.Single(await FoliosAsync(stay));
        var room = guest.Charges!.Single(charge => charge.ChargeKind == LedgerChargeKind.Stay);
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(Kind: BillingPartyKind.Company, Name: "Payer Co", Currency: "EUR"));
        var folio = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(stay.BookingId, stay.Year, PayerId: company.Id, Name: "Payer Co"));
        var moved = await _client.PostAsJsonAsync($"/api/billing/folios/{guest.Id}/move", new BillingChargeMoveRequest(TargetFolioId: folio.Id, ChargeId: room.Id));
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
        var issued = await IssueAsync((await DraftAsync(stay, folio.Id)).Id!);
        Assert.Equal(company.Id, issued.PayerId);
        Assert.False(string.IsNullOrWhiteSpace(issued.DebtorId));
        if (taxPricing == "Exclusive")
            Assert.Equal(220.00m, issued.GrossTotal);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task An_interrupted_move_leaves_the_stay_billable_after_restart(string taxPricing)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync();
        var guest = Assert.Single(await FoliosAsync(stay));
        var room = guest.Charges!.Single(charge => charge.ChargeKind == LedgerChargeKind.Stay);
        await IssueAsync((await DraftAsync(stay, guest.Id)).Id!);
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(Kind: BillingPartyKind.Company, Name: "Crash Co", Currency: "EUR"));
        var target = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(stay.BookingId, stay.Year, PayerId: company.Id, Name: "Crash Co"));
        var fault = _factory.Services.GetRequiredService<BillingFault>();
        fault.FailAfterWrites = fault.Writes + 1;
        var interrupted = await _client.PostAsJsonAsync($"/api/billing/folios/{guest.Id}/move", new BillingChargeMoveRequest(TargetFolioId: target.Id, ChargeId: room.Id));
        Assert.False(interrupted.IsSuccessStatusCode);

        _client.Dispose();
        _factory.Dispose();
        fault.FailAfterWrites = null;
        await StartAsync(taxPricing, _root);
        var billing = _factory.Services.GetRequiredService<BillingService>();
        await billing.RecoverWriteAheadAsync();
        var folios = await FoliosAsync(stay);
        var charges = folios.SelectMany(folio => folio.Charges ?? []).Where(charge => charge.Gross > 0).ToList();
        Assert.Contains(charges, charge => charge.ChargeKind == LedgerChargeKind.Stay && charge.Gross == room.Gross);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task Seeded_billing_sequence_keeps_the_invariants_after_every_step(string taxPricing)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync();
        var random = new Random(20260615);
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company, Name: "Sequence Co", Currency: "EUR"));
        await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(
            stay.BookingId, stay.Year, PayerId: company.Id, Name: "Sequence Co"));

        for (var step = 0; step < 8; step++)
        {
            var folios = await FoliosAsync(stay);
            var charges = folios.SelectMany(folio => folio.Charges ?? []).Where(charge => charge.Gross > 0).ToList();
            var action = random.Next(0, 4);
            if (action == 0 && charges.Count > 0)
            {
                var charge = charges[random.Next(charges.Count)];
                var target = folios[random.Next(folios.Count)];
                if (!string.Equals(charge.FolioId, target.Id, StringComparison.OrdinalIgnoreCase))
                {
                    await _client.PostAsJsonAsync($"/api/billing/folios/{charge.FolioId}/move", new BillingChargeMoveRequest(
                        TargetFolioId: target.Id, ChargeId: charge.Id));
                }
            }
            else if (action == 1)
            {
                var folio = folios[random.Next(folios.Count)];
                var draftResponse = await _client.PostAsJsonAsync("/api/billing/documents/draft", new BillingDraftRequest(
                    stay.BookingId, stay.Year, Type: BillingDocumentType.Invoice, FolioId: folio.Id));
                if (draftResponse.IsSuccessStatusCode)
                {
                    var draft = await draftResponse.Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
                    await _client.PostAsJsonAsync($"/api/billing/documents/{draft!.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"));
                }
            }
            else if (action == 2)
            {
                var issued = (await DocumentsAsync(stay)).FirstOrDefault(row =>
                    row.Type == BillingDocumentType.Invoice && row.State == BillingDocumentState.Issued);
                if (issued?.Id is not null)
                {
                    var creditResponse = await _client.PostAsJsonAsync($"/api/billing/documents/{issued.Id}/credit", new BillingCreditRequest(Full: false, Amount: 10.00m));
                    if (creditResponse.IsSuccessStatusCode)
                    {
                        var credit = await creditResponse.Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
                        await _client.PostAsJsonAsync($"/api/billing/documents/{credit!.Id}/issue", new BillingIssueRequest(credit.Id, "Desk"));
                    }
                }
            }
            else
            {
                var debtors = await _client.GetFromJsonAsync<List<BillingDebtorDto>>("/api/billing/debtors", Json) ?? [];
                var debtor = debtors.FirstOrDefault(row => row.PayerId == company.Id);
                if (debtor?.Id is not null && debtor.Balance > 0)
                {
                    var items = await _client.GetFromJsonAsync<List<BillingOpenItemDto>>($"/api/billing/debtors/{debtor.Id}/open-items", Json) ?? [];
                    var open = items.FirstOrDefault(item => item.OpenAmount > 0);
                    if (open?.InvoiceId is not null)
                    {
                        var pay = Math.Min(15.00m, open.OpenAmount);
                        await _client.PostAsJsonAsync($"/api/billing/debtors/{debtor.Id}/payments", new BillingDebtorPaymentRequest(
                            pay, "transfer", "SEQ-" + step, "seq-" + step,
                            [new BillingAllocationDto(open.InvoiceId, Amount: pay)]));
                    }
                }
            }

            await BillingInvariants.AssertAsync(_factory.Services);
        }

        // Also exercise policy events (cancel, no-show, late-arrival) on separate stays in the same sequence
        var cancelStay = await SeedStayAsync(arrival: FixedNow.Date.AddDays(5), departure: FixedNow.Date.AddDays(7));
        await IssueAsync((await DraftAsync(cancelStay, Assert.Single(await FoliosAsync(cancelStay)).Id)).Id!);
        var cancelResp = await _client.PostAsync($"/api/bookings/{cancelStay.Year}/{cancelStay.BookingId}/cancel", null);
        Assert.True(cancelResp.IsSuccessStatusCode, await cancelResp.Content.ReadAsStringAsync());
        await BillingInvariants.AssertAsync(_factory.Services);

        var lateStay = await SeedStayAsync(arrival: FixedNow.Date.AddDays(-1), departure: FixedNow.Date.AddDays(2));
        await _client.PostAsJsonAsync($"/api/bookings/{lateStay.Year}/{lateStay.BookingId}/no-show", new { Notes = "late", Status = "NoShow" });
        var lateResp = await _client.PostAsJsonAsync($"/api/bookings/{lateStay.Year}/{lateStay.BookingId}/late-arrival", new PolicyApplyRequest(StayPolicyEvent.LateArrival, "next day"));
        Assert.True(lateResp.IsSuccessStatusCode, await lateResp.Content.ReadAsStringAsync());
        await BillingInvariants.AssertAsync(_factory.Services);

        // Prepayment -> payment -> final settlement in the same seeded run
        var prepayStay = await SeedStayAsync(arrival: FixedNow.Date.AddDays(10), departure: FixedNow.Date.AddDays(12), addExtra: false);
        var prepayDraft = await PostAsync<BillingDocumentDto>("/api/billing/prepayments", new BillingPrepaymentRequest(
            BookingId: prepayStay.BookingId, Year: prepayStay.Year, Percent: 50m));
        var prepayIssued = await IssueAsync(prepayDraft.Id!);
        var prepayPay = await _client.PostAsJsonAsync($"/api/billing/documents/{prepayIssued.Id}/payments", new BillingPrepaymentPaymentRequest(
            prepayIssued.GrossTotal, "transfer", "SEQ-PRE", "seq-pre-pay"));
        Assert.True(prepayPay.IsSuccessStatusCode, await prepayPay.Content.ReadAsStringAsync());
        var finalDraft = await PostAsync<BillingDocumentDto>("/api/billing/documents/final", new BillingDraftRequest(
            prepayStay.BookingId, prepayStay.Year));
        await IssueAsync(finalDraft.Id!);
        await BillingInvariants.AssertAsync(_factory.Services);

        // Dunning preview and run on open items keep invariants intact
        var dunRun = await _client.PostAsync("/api/billing/dunning/run", null);
        Assert.True(dunRun.IsSuccessStatusCode, await dunRun.Content.ReadAsStringAsync());
        await BillingInvariants.AssertAsync(_factory.Services);
        await BillingInvariants.AssertAsync(_factory.Services);
    }


    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task Single_booking_split_invoiced_then_cancelled_at_50_percent_agrees_with_ledger(string taxPricing)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync(arrival: FixedNow.Date.AddDays(5), departure: FixedNow.Date.AddDays(7), addExtra: false);
        var guest = Assert.Single(await FoliosAsync(stay));
        var room = guest.Charges!.Single(charge => charge.ChargeKind == LedgerChargeKind.Stay);
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(Kind: BillingPartyKind.Company, Name: "SplitCancel Co", Currency: "EUR"));
        var target = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(stay.BookingId, stay.Year, PayerId: company.Id, Name: "SplitCancel Co"));
        var split = await _client.PostAsJsonAsync($"/api/billing/folios/{guest.Id}/move", new BillingChargeMoveRequest(TargetFolioId: target.Id, ChargeId: room.Id, Percent: 50m));
        Assert.True(split.IsSuccessStatusCode, await split.Content.ReadAsStringAsync());

        var guestInv = await IssueAsync((await DraftAsync(stay, guest.Id)).Id!);
        var compInv = await IssueAsync((await DraftAsync(stay, target.Id)).Id!);

        var cancel = await _client.PostAsync($"/api/bookings/{stay.Year}/{stay.BookingId}/cancel", null);
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync());

        var docs = await DocumentsAsync(stay);
        var credits = docs.Where(row => row.Type == BillingDocumentType.CreditNote && row.State == BillingDocumentState.Issued).ToList();
        Assert.Contains(credits, row => row.RelatedDocumentId == guestInv.Id);
        Assert.Contains(credits, row => row.RelatedDocumentId == compInv.Id);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task Split_unbilled_stay_cancelled_reduces_both_parts_pro_rata(string taxPricing)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync(arrival: FixedNow.Date.AddDays(5), departure: FixedNow.Date.AddDays(7), addExtra: false);
        var guest = Assert.Single(await FoliosAsync(stay));
        var room = guest.Charges!.Single(charge => charge.ChargeKind == LedgerChargeKind.Stay);
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(Kind: BillingPartyKind.Company, Name: "UnbilledSplit Co", Currency: "EUR"));
        var target = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(stay.BookingId, stay.Year, PayerId: company.Id, Name: "UnbilledSplit Co"));
        var split = await _client.PostAsJsonAsync($"/api/billing/folios/{guest.Id}/move", new BillingChargeMoveRequest(TargetFolioId: target.Id, ChargeId: room.Id, Percent: 50m));
        Assert.True(split.IsSuccessStatusCode, await split.Content.ReadAsStringAsync());

        var cancel = await _client.PostAsync($"/api/bookings/{stay.Year}/{stay.BookingId}/cancel", null);
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync());

        var guestInv = await IssueAsync((await DraftAsync(stay, guest.Id)).Id!);
        var compInv = await IssueAsync((await DraftAsync(stay, target.Id)).Id!);
        var expectedStayTotal = taxPricing == "Exclusive" ? 110.00m : 100.00m;
        Assert.Equal(expectedStayTotal, guestInv.GrossTotal + compInv.GrossTotal);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task Group_with_half_room_B_on_company_folio_both_invoiced_then_room_B_cancelled(string taxPricing)
    {
        await StartAsync(taxPricing);
        var arr = FixedNow.Date.AddDays(5);
        var dep = FixedNow.Date.AddDays(7);
        var roomA = await SeedStayAsync(arr, dep, groupCode: "grp-half-b", addExtra: false);
        var roomB = await SeedStayAsync(arr, dep, groupCode: "grp-half-b", addExtra: false);

        var groupFolios = await _client.GetFromJsonAsync<List<BillingFolioDto>>($"/api/billing/groups/{Uri.EscapeDataString("g:grp-half-b")}/folios", Json) ?? [];
        var mainFolio = groupFolios.First(folio => folio.IsDefault);
        var roomBStay = mainFolio.Charges!.Single(charge => charge.BookingId == roomB.BookingId && charge.ChargeKind == LedgerChargeKind.Stay);

        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(Kind: BillingPartyKind.Company, Name: "HalfB Co", Currency: "EUR"));
        var compFolio = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(roomB.BookingId, roomB.Year, GroupKey: "g:grp-half-b", PayerId: company.Id, Name: "HalfB Co"));
        var split = await _client.PostAsJsonAsync($"/api/billing/folios/{mainFolio.Id}/move", new BillingChargeMoveRequest(TargetFolioId: compFolio.Id, ChargeId: roomBStay.Id, Percent: 50m));
        Assert.True(split.IsSuccessStatusCode, await split.Content.ReadAsStringAsync());

        var groupDraft = await PostAsync<BillingDocumentDto>("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "grp-half-b", Year: roomA.Year));
        var groupIssued = await IssueAsync(groupDraft.Id!);
        var compIssued = await IssueAsync((await DraftAsync(roomB, compFolio.Id)).Id!);

        var cancel = await _client.PostAsync($"/api/bookings/{roomB.Year}/{roomB.BookingId}/cancel", null);
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync());

        var docsB = await DocumentsAsync(roomB);
        var credits = docsB.Where(row => row.Type == BillingDocumentType.CreditNote && row.State == BillingDocumentState.Issued).ToList();
        Assert.Contains(credits, row => row.RelatedDocumentId == groupIssued.Id);
        Assert.Contains(credits, row => row.RelatedDocumentId == compIssued.Id);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task Group_cancel_before_invoice_bills_300_stay_for_two_200_rooms(string taxPricing)
    {
        await StartAsync(taxPricing);
        var arr = FixedNow.Date.AddDays(5);
        var dep = FixedNow.Date.AddDays(7);
        var keep = await SeedStayAsync(arr, dep, groupCode: "grp-pre-cancel", addExtra: false);
        var drop = await SeedStayAsync(arr, dep, groupCode: "grp-pre-cancel", addExtra: false);

        var cancel = await _client.PostAsync($"/api/bookings/{drop.Year}/{drop.BookingId}/cancel", null);
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync());

        var draft = await PostAsync<BillingDocumentDto>("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "grp-pre-cancel", Year: keep.Year));
        var issued = await IssueAsync(draft.Id!);
        var stayGross = issued.Lines!.Where(line => !line.CityTax).Sum(line => line.Gross);
        Assert.Equal(taxPricing == "Exclusive" ? 330.00m : 300.00m, stayGross);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task Prepayment_100_on_250_with_company_and_guest_folios_is_deducted_once(string taxPricing)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync(prepaidAmount: 100.0, addExtra: true);
        var guest = Assert.Single(await FoliosAsync(stay));
        var room = guest.Charges!.Single(charge => charge.ChargeKind == LedgerChargeKind.Stay);

        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(Kind: BillingPartyKind.Company, Name: "Prepaid Co", Currency: "EUR"));
        var compFolio = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(stay.BookingId, stay.Year, PayerId: company.Id, Name: "Prepaid Co"));
        var move = await _client.PostAsJsonAsync($"/api/billing/folios/{guest.Id}/move", new BillingChargeMoveRequest(TargetFolioId: compFolio.Id, ChargeId: room.Id));
        Assert.True(move.IsSuccessStatusCode, await move.Content.ReadAsStringAsync());

        var compInv = await IssueAsync((await DraftAsync(stay, compFolio.Id)).Id!);
        var guestInv = await IssueAsync((await DraftAsync(stay, guest.Id)).Id!);

        Assert.Equal(100.00m, compInv.PrepaidAmount);
        Assert.Equal(0m, guestInv.PrepaidAmount);
        var openItems = await _client.GetFromJsonAsync<List<BillingOpenItemDto>>($"/api/billing/debtors/{compInv.DebtorId}/open-items", Json) ?? [];
        var item = Assert.Single(openItems, row => row.InvoiceId == compInv.Id);
        Assert.Equal(compInv.GrossTotal - 100.00m, item.OpenAmount);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive")]
    [InlineData("Inclusive")]
    public async Task Concurrent_double_submits_issue_and_credit_once(string taxPricing)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync();
        var guest = Assert.Single(await FoliosAsync(stay));
        var draft = await DraftAsync(stay, guest.Id);

        var issueTasks = new[]
        {
            _client.PostAsJsonAsync($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk-1")),
            _client.PostAsJsonAsync($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk-2"))
        };
        var issueResults = await Task.WhenAll(issueTasks);
        Assert.Contains(issueResults, r => r.IsSuccessStatusCode);

        var issued = Assert.Single(await DocumentsAsync(stay), row => row.Type == BillingDocumentType.Invoice && row.State == BillingDocumentState.Issued);
        var c1 = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{issued.Id}/credit", new BillingCreditRequest(Full: true));
        var c2 = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{issued.Id}/credit", new BillingCreditRequest(Full: true));
        var creditResults = await Task.WhenAll(
            _client.PostAsJsonAsync($"/api/billing/documents/{c1.Id}/issue", new BillingIssueRequest(c1.Id, "Desk-1")),
            _client.PostAsJsonAsync($"/api/billing/documents/{c2.Id}/issue", new BillingIssueRequest(c2.Id, "Desk-2")));
        Assert.Single(creditResults, r => r.IsSuccessStatusCode);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Theory]
    [InlineData("Exclusive", false)]
    [InlineData("Inclusive", false)]
    [InlineData("Exclusive", true)]
    [InlineData("Inclusive", true)]
    public async Task Crash_injection_during_split_move_issue_payment_and_cancel_recovers_cleanly(string taxPricing, bool failDuringCommit)
    {
        await StartAsync(taxPricing);
        var stay = await SeedStayAsync(arrival: FixedNow.Date.AddDays(5), departure: FixedNow.Date.AddDays(7));
        var guest = Assert.Single(await FoliosAsync(stay));
        var room = guest.Charges!.Single(charge => charge.ChargeKind == LedgerChargeKind.Stay);
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(Kind: BillingPartyKind.Company, Name: "Fault Co", Currency: "EUR"));
        var target = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(stay.BookingId, stay.Year, PayerId: company.Id, Name: "Fault Co"));

        async Task ArmAndRestartAsync(Func<Task<HttpResponseMessage>> op)
        {
            var fault = _factory.Services.GetRequiredService<BillingFault>();
            if (failDuringCommit)
                fault.FailAfterCommitWrites = fault.CommitWrites + 1;
            else
                fault.FailAfterWrites = fault.Writes + 1;
            var resp = await op();
            Assert.False(resp.IsSuccessStatusCode);
            _client.Dispose();
            _factory.Dispose();
            await StartAsync(taxPricing, _root);
            await _factory.Services.GetRequiredService<BillingService>().RecoverWriteAheadAsync();
            await BillingInvariants.AssertAsync(_factory.Services);
        }

        // 1. Crash during split
        await ArmAndRestartAsync(() => _client.PostAsJsonAsync($"/api/billing/folios/{guest.Id}/move", new BillingChargeMoveRequest(TargetFolioId: target.Id, ChargeId: room.Id, Percent: 50m)));

        // Ensure split is done (either rolled forward or retry after rollback)
        var afterSplit = await FoliosAsync(stay);
        var targetAfterSplit = afterSplit.Single(f => f.Id == target.Id);
        if ((targetAfterSplit.Charges?.Count ?? 0) == 0)
        {
            var r = await _client.PostAsJsonAsync($"/api/billing/folios/{guest.Id}/move", new BillingChargeMoveRequest(TargetFolioId: target.Id, ChargeId: room.Id, Percent: 50m));
            Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        }

        // 2. Crash during issue
        var compDraft = await DraftAsync(stay, target.Id);
        await ArmAndRestartAsync(() => _client.PostAsJsonAsync($"/api/billing/documents/{compDraft.Id}/issue", new BillingIssueRequest(compDraft.Id, "Desk")));

        var docsAfterIssue = await DocumentsAsync(stay);
        var compIssued = docsAfterIssue.FirstOrDefault(d => d.Id == compDraft.Id && d.State == BillingDocumentState.Issued)
            ?? await IssueAsync(compDraft.Id!);

        // 3. Crash during move of invoiced charge
        var compCharge = (await FoliosAsync(stay)).Single(f => f.Id == target.Id).Charges!.First(c => c.Gross > 0);
        await ArmAndRestartAsync(() => _client.PostAsJsonAsync($"/api/billing/folios/{target.Id}/move", new BillingChargeMoveRequest(TargetFolioId: guest.Id, ChargeId: compCharge.Id)));

        // Re-invoice company folio if move rolled forward
        var freshComp = (await FoliosAsync(stay)).Single(f => f.Id == target.Id);
        if ((freshComp.Charges?.Count ?? 0) == 0)
        {
            var moveBack = await _client.PostAsJsonAsync($"/api/billing/folios/{guest.Id}/move", new BillingChargeMoveRequest(TargetFolioId: target.Id, ChargeId: compCharge.Id));
            Assert.True(moveBack.IsSuccessStatusCode, await moveBack.Content.ReadAsStringAsync());
            compIssued = await IssueAsync((await DraftAsync(stay, target.Id)).Id!);
        }

        // 4. Crash during debtor payment
        var debtorId = compIssued.DebtorId!;
        var openItems = await _client.GetFromJsonAsync<List<BillingOpenItemDto>>($"/api/billing/debtors/{debtorId}/open-items", Json) ?? [];
        var openItem = openItems.First(i => i.OpenAmount > 0);
        await ArmAndRestartAsync(() => _client.PostAsJsonAsync($"/api/billing/debtors/{debtorId}/payments", new BillingDebtorPaymentRequest(
            10.00m, "transfer", "CRASH-PAY", "crash-pay-1", [new BillingAllocationDto(openItem.InvoiceId!, Amount: 10.00m)])));

        // 5. Crash during cancellation
        await ArmAndRestartAsync(() => _client.PostAsync($"/api/bookings/{stay.Year}/{stay.BookingId}/cancel", null));
    }

    private async Task StartAsync(string taxPricing, string? root = null)
    {
        _taxPricing = taxPricing;
        _root = root ?? Path.Combine(Path.GetTempPath(), "api-billing-ledger-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataRoot", _root);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBillingClock>();
                services.AddSingleton<IBillingClock>(new FixedBillingClock(FixedNow));
            });
        });
        _client = _factory.CreateClient();
        var save = await _client.PutAsJsonAsync("/api/system/configuration", new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            DefaultYear = 2026,
            TimeZoneId = "UTC",
            DefaultPaymentTermsDays = 14,
            Settings = new Dictionary<string, string>
            {
                ["TaxPricing"] = _taxPricing,
                ["TaxRateStay"] = "10",
                ["TaxRateProduct"] = "22",
                ["CityTaxBasis"] = "RoomNight",
                ["CityTaxAmount"] = "2.50"
            }
        });
        Assert.True(save.IsSuccessStatusCode, await save.Content.ReadAsStringAsync());
    }

    private async Task<(string BookingId, int Year)> SeedStayAsync(
        DateTime? arrival = null,
        DateTime? departure = null,
        string? groupCode = null,
        double? prepaidAmount = null,
        bool addExtra = true)
    {
        var arr = (arrival ?? new DateTime(2026, 6, 10)).ToString("yyyy-MM-dd");
        var dep = (departure ?? new DateTime(2026, 6, 12)).ToString("yyyy-MM-dd");
        var room = await PostAsync<IdName>("/api/rooms", new { Name = "LG-" + Guid.NewGuid().ToString("N")[..6], Capacity = 2 });
        var tariff = await PostAsync<IdName>("/api/tariffs", new { Year = 2026, Name = "Rack " + room.Id, ApplicabilityMode = "AnyDay", PricePerNight = 100.0, IsActive = true });
        var assign = await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariff.Id, TargetType = "Room", TargetId = room.Id });
        Assert.True(assign.IsSuccessStatusCode, await assign.Content.ReadAsStringAsync());
        var client = await PostAsync<IdName>("/api/clients", new { LastName = "Ledger", FirstName = "Guest", Language = "en", Nation = "IT" });
        var booking = await PostAsync<BookingDto>("/api/bookings", new
        {
            Year = 2026,
            ClientId = client.Id,
            RoomId = room.Id,
            ArrivalDate = arr,
            DepartureDate = dep,
            Status = "Confirmed",
            ExpectedGuestCount = 1,
            GroupCode = groupCode,
            PrepaidAmount = prepaidAmount
        });
        if (addExtra)
        {
            var cost = await _client.PostAsJsonAsync("/api/booking-costs", new { Year = 2026, BookingId = booking.Id, Amount = 50.0, Description = "Breakfast" });
            Assert.True(cost.IsSuccessStatusCode, await cost.Content.ReadAsStringAsync());
        }
        return (booking.Id!, 2026);
    }

    private async Task<List<BillingFolioDto>> FoliosAsync((string BookingId, int Year) stay)
        => await _client.GetFromJsonAsync<List<BillingFolioDto>>($"/api/billing/bookings/{stay.Year}/{stay.BookingId}/folios", Json) ?? [];

    private async Task<List<BillingDocumentDto>> DocumentsAsync((string BookingId, int Year) stay)
        => await _client.GetFromJsonAsync<List<BillingDocumentDto>>($"/api/billing/documents?bookingId={stay.BookingId}&year={stay.Year}", Json) ?? [];

    private async Task<List<LedgerLineDto>> LedgerAsync((string BookingId, int Year) stay)
        => await _client.GetFromJsonAsync<List<LedgerLineDto>>($"/api/ledger/lines?from=2026-01-01&to=2026-12-31&bookingId={stay.BookingId}", Json) ?? [];

    private Task<BillingDocumentDto> DraftAsync((string BookingId, int Year) stay, string? folioId)
        => PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(
            stay.BookingId, stay.Year, Type: BillingDocumentType.Invoice, FolioId: folioId));

    private async Task<BillingDocumentDto> IssueAsync(string id)
    {
        var response = await _client.PostAsJsonAsync($"/api/billing/documents/{id}/issue", new BillingIssueRequest(id, "Desk"));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<BillingDocumentDto>(Json))!;
    }

    private async Task<T> PostAsync<T>(string path, object body)
    {
        var response = await _client.PostAsJsonAsync(path, body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, path + " " + (int)response.StatusCode + " " + text);
        return JsonSerializer.Deserialize<T>(text, Json)!;
    }

    private sealed record IdName(string? Id, string? Name);
    private sealed record BookingDto(string? Id);
    private sealed class LedgerLineDto
    {
        public string? EntryType { get; set; }
        public string? AccountCode { get; set; }
        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
    }
}
