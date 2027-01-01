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

/// <summary>A payment on any booking covered by an issued group invoice settles that invoice's open item.</summary>
[Collection("Sequential")]
public sealed class GroupInvoiceSettlementTests : IAsyncLifetime
{
    private static readonly DateTime FixedNow = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly FixedToday = DateOnly.FromDateTime(FixedNow);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private sealed class MutableBillingClock(DateTime start) : IBillingClock
    {
        public DateTime UtcNow { get; set; } = start;
    }

    private MutableBillingClock _clock = null!;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public async Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "api-group-settlement-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("DataRoot", _root);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IBillingClock>();
                _clock = new MutableBillingClock(FixedNow);
                services.AddSingleton<IBillingClock>(_clock);
            });
        });
        _client = _factory.CreateClient();
        var save = await _client.PutAsJsonAsync("/api/system/configuration", new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            DefaultYear = FixedToday.Year,
            TimeZoneId = "UTC"
        });
        Assert.True(save.IsSuccessStatusCode, await save.Content.ReadAsStringAsync());
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
            await BillingInvariants.AssertAsync(_factory.Services);
        _client.Dispose();
        _factory.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public async Task Group_invoice_paid_through_booking_payments_is_settled()
    {
        var first = await SeedRoomAsync("SA", "settle-group");
        var second = await SeedRoomAsync("SB", "settle-group");
        var draft = await PostAsync<BillingDocumentDto>("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "settle-group", Year: first.Year));
        var issued = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"));
        Assert.Equal(400m, issued.GrossTotal);

        await PayAsync(first, 200m);
        await PayAsync(second, 200m);

        var preview = await _client.GetFromJsonAsync<List<BillingDunningPreviewItemDto>>("/api/billing/dunning/preview", Json);
        _clock.UtcNow = FixedNow.AddDays(40);
        preview = await _client.GetFromJsonAsync<List<BillingDunningPreviewItemDto>>("/api/billing/dunning/preview", Json);
        var item = preview!.FirstOrDefault(row => row.InvoiceId == issued.Id);
        Assert.True(item is null || item.OpenAmount == 0m, "Group invoice still open for " + item?.OpenAmount);

        var doc = await _client.GetFromJsonAsync<BillingDocumentDto>($"/api/billing/documents/{issued.Id}", Json);
        Assert.Equal(400m, doc!.PaidAmount);
        await BillingInvariants.AssertAsync(_factory.Services);
    }


    [Fact]
    public async Task Partial_multiple_and_early_payments_and_refunds_settle_the_group_invoice()
    {
        // Payments before the invoice is issued.
        var a1 = await SeedRoomAsync("PA", "early-group");
        var a2 = await SeedRoomAsync("PB", "early-group");
        await PayAsync(a1, 150m);
        await PayAsync(a2, 50m, "deposit");
        var draft = await PostAsync<BillingDocumentDto>("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "early-group", Year: a1.Year));
        var early = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"));
        var item = await OpenItemAsync(early.Id!);
        Assert.NotNull(item);
        Assert.Equal(early.GrossTotal - 200m, item!.OpenAmount);

        // Partial payment, then several payments, then a refund.
        await PayAsync(a2, 100m);
        item = await OpenItemAsync(early.Id!);
        Assert.Equal(early.GrossTotal - 300m, item!.OpenAmount);
        await PayAsync(a1, 40m);
        await PayAsync(a2, 60m);
        item = await OpenItemAsync(early.Id!);
        Assert.Equal(0m, item!.OpenAmount);
        await PayAsync(a1, 30m, "refund");
        item = await OpenItemAsync(early.Id!);
        Assert.Equal(30m, item!.OpenAmount);
        var doc = await _client.GetFromJsonAsync<BillingDocumentDto>($"/api/billing/documents/{early.Id}", Json);
        Assert.Equal(early.GrossTotal - 30m, doc!.PaidAmount);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task One_member_paying_for_the_group_and_a_credit_note_settle_the_group_invoice()
    {
        var b1 = await SeedRoomAsync("CA", "credit-settle");
        var b2 = await SeedRoomAsync("CB", "credit-settle");
        var draft = await PostAsync<BillingDocumentDto>("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "credit-settle", Year: b1.Year));
        var issued = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"));
        await PayAsync(b2, issued.GrossTotal);
        var item = await OpenItemAsync(issued.Id!);
        Assert.Equal(0m, item!.OpenAmount);

        var c1 = await SeedRoomAsync("CC", "credit-note-group");
        var c2 = await SeedRoomAsync("CD", "credit-note-group");
        draft = await PostAsync<BillingDocumentDto>("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "credit-note-group", Year: c1.Year));
        var credited = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"));
        var credit = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{credited.Id}/credit", new BillingCreditRequest(Full: false, Amount: 50m, Reason: "Goodwill"));
        await PostAsync<BillingDocumentDto>($"/api/billing/documents/{credit.Id}/issue", new BillingIssueRequest(credit.Id, "Desk"));
        item = await OpenItemAsync(credited.Id!);
        Assert.Equal(credited.GrossTotal - 50m, item!.OpenAmount);
        await PayAsync(c1, 100m);
        await PayAsync(c2, credited.GrossTotal - 150m);
        item = await OpenItemAsync(credited.Id!);
        Assert.Equal(0m, item!.OpenAmount);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task Company_group_invoice_is_settled_by_booking_payments_and_debtor_payments()
    {
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company, Name: "Group Tours GmbH", Language: "de", Currency: "EUR", Country: "DE"));
        var d1 = await SeedRoomAsync("DA", "debtor-group");
        var d2 = await SeedRoomAsync("DB", "debtor-group");
        var draft = await PostAsync<BillingDocumentDto>("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "debtor-group", Year: d1.Year, PayerId: company.Id));
        var issued = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"));
        Assert.False(string.IsNullOrWhiteSpace(issued.DebtorId));
        var item = await OpenItemAsync(issued.Id!);
        Assert.Equal(issued.GrossTotal, item!.OpenAmount);

        // A booking payment credits the guest ledger, which a debtor invoice already cleared to receivables,
        // so it does not settle the debtor's open item; the debtor payment does.
        await PayAsync(d1, 100m);
        item = await OpenItemAsync(issued.Id!);
        Assert.Equal(issued.GrossTotal, item!.OpenAmount);

        var pay = await _client.PostAsJsonAsync($"/api/billing/debtors/{issued.DebtorId}/payments", new BillingDebtorPaymentRequest(
            150m, "transfer", "TRF", "debtor-group-pay",
            [new BillingAllocationDto(issued.Id, Amount: 150m)]));
        Assert.True(pay.IsSuccessStatusCode, await pay.Content.ReadAsStringAsync());
        item = await OpenItemAsync(issued.Id!);
        Assert.Equal(issued.GrossTotal - 150m, item!.OpenAmount);
        pay = await _client.PostAsJsonAsync($"/api/billing/debtors/{issued.DebtorId}/payments", new BillingDebtorPaymentRequest(
            issued.GrossTotal - 150m, "transfer", "TRF2", "debtor-group-pay-2",
            [new BillingAllocationDto(issued.Id, Amount: issued.GrossTotal - 150m)]));
        Assert.True(pay.IsSuccessStatusCode, await pay.Content.ReadAsStringAsync());
        item = await OpenItemAsync(issued.Id!);
        Assert.Equal(0m, item!.OpenAmount);
        var debtor = await _client.GetFromJsonAsync<BillingDebtorDto>($"/api/billing/debtors/{issued.DebtorId}", Json);
        Assert.Equal(0m, debtor!.Balance);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task Split_guest_folios_take_a_booking_payment_on_the_room_charge_folio_first()
    {
        var stay = await SeedRoomAsync("FA");
        var extra = await _client.PostAsJsonAsync("/api/booking-costs", new { Year = stay.Year, BookingId = stay.Id, Amount = 50.0, Description = "Minibar" });
        Assert.True(extra.IsSuccessStatusCode, await extra.Content.ReadAsStringAsync());
        var company = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Company, Name: "Split Co", Language: "en", Currency: "EUR", Country: "DE"));
        var folios = await _client.GetFromJsonAsync<List<BillingFolioDto>>($"/api/billing/bookings/{stay.Year}/{stay.Id}/folios", Json);
        var guestFolio = Assert.Single(folios!);
        var guestPayer = await PostAsync<BillingPayerDto>("/api/billing/payers", new BillingPayerWriteDto(
            Kind: BillingPartyKind.Guest, Name: "Split Guest", Language: "en", Currency: "EUR"));
        var extrasFolio = await PostAsync<BillingFolioDto>("/api/billing/folios", new BillingFolioWriteDto(stay.Id, stay.Year, PayerId: guestPayer.Id, Name: "Split Guest"));
        var moved = await _client.PostAsJsonAsync($"/api/billing/folios/{guestFolio.Id}/move", new BillingChargeMoveRequest(TargetFolioId: extrasFolio.Id, ChargeKind: LedgerChargeKind.Extra));
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());

        // Both folios are billed to guests, so both invoices are guest invoices.
        var roomInvoice = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(stay.Id, stay.Year, Type: BillingDocumentType.Invoice, FolioId: guestFolio.Id));
        roomInvoice = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{roomInvoice.Id}/issue", new BillingIssueRequest(roomInvoice.Id, "Desk"));
        var extrasInvoice = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(stay.Id, stay.Year, PayerId: guestPayer.Id, Type: BillingDocumentType.Invoice, FolioId: extrasFolio.Id));
        extrasInvoice = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{extrasInvoice.Id}/issue", new BillingIssueRequest(extrasInvoice.Id, "Desk"));
        Assert.Equal(200m, roomInvoice.GrossTotal);

        await PayAsync(stay, 200m);
        Assert.Equal(0m, (await OpenItemAsync(roomInvoice.Id!))!.OpenAmount);
        Assert.Equal(extrasInvoice.GrossTotal, (await OpenItemAsync(extrasInvoice.Id!))!.OpenAmount);

        await PayAsync(stay, extrasInvoice.GrossTotal);
        Assert.Equal(0m, (await OpenItemAsync(extrasInvoice.Id!))!.OpenAmount);
        Assert.Equal(0m, (await OpenItemAsync(roomInvoice.Id!))!.OpenAmount);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task Maintenance_repair_resettles_group_invoices_stored_before_the_fix_and_is_idempotent()
    {
        var e1 = await SeedRoomAsync("RA", "repair-group");
        var e2 = await SeedRoomAsync("RB", "repair-group");
        var draft = await PostAsync<BillingDocumentDto>("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "repair-group", Year: e1.Year));
        var issued = await PostAsync<BillingDocumentDto>($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"));
        await PayAsync(e1, 200m);
        await PayAsync(e2, 200m);

        // Stored state as the old dunning sync left it: only the lead booking's payment counted, no allocations.
        var store = _factory.Services.GetRequiredService<IKeyValueStore>();
        var itemId = BillingService.OpenItemId(issued.Id!);
        var stale = (await store.GetAsync<HotelDruid.Api.Models.BillingOpenItemStorage>(BillingService.OpenItemCollection, itemId))!;
        stale.OriginalAmount = 200m;
        stale.OpenAmount = 200m;
        stale.Allocations = [];
        await store.UpdateAsync(BillingService.OpenItemCollection, itemId, stale);

        var dry = await _client.PostAsync("/api/maintenance/indexes/validate?repair=false", null);
        Assert.True(dry.IsSuccessStatusCode, await dry.Content.ReadAsStringAsync());
        Assert.Equal(200m, (await OpenItemAsync(issued.Id!))!.OpenAmount);

        var repair = await _client.PostAsync("/api/maintenance/indexes/validate?repair=true", null);
        Assert.True(repair.IsSuccessStatusCode, await repair.Content.ReadAsStringAsync());
        var fixedItem = await OpenItemAsync(issued.Id!);
        Assert.Equal(0m, fixedItem!.OpenAmount);
        Assert.Equal(400m, fixedItem.Allocations.Sum(a => a.Amount));

        var again = await _factory.Services.GetRequiredService<BillingService>().RepairOpenItemsAsync();
        Assert.Equal(0, again);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    private async Task<HotelDruid.Api.Models.BillingOpenItemStorage?> OpenItemAsync(string invoiceId)
        => await _factory.Services.GetRequiredService<IKeyValueStore>()
            .GetAsync<HotelDruid.Api.Models.BillingOpenItemStorage>(BillingService.OpenItemCollection, BillingService.OpenItemId(invoiceId));

    private async Task PayAsync(BookingDto booking, decimal amount, string type = "payment")
    {
        var response = await _client.PostAsJsonAsync($"/api/bookings/{booking.Year}/{booking.Id}/transactions",
            new { Type = type, Amount = amount, Method = "cash" });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<BookingDto> SeedRoomAsync(string suffix, string? group = null)
    {
        var room = await PostAsync<RoomDto>("/api/rooms", new { Name = suffix + "-" + Guid.NewGuid().ToString("N")[..4], Capacity = 2 });
        var tariff = await PostAsync<IdName>("/api/tariffs", new { Name = "Rack " + suffix + Guid.NewGuid().ToString("N")[..4], ApplicabilityMode = "AnyDay", PricePerNight = 100.0, IsActive = true });
        var assign = await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariff.Id, TargetType = "Room", TargetId = room.Id });
        Assert.True(assign.IsSuccessStatusCode, await assign.Content.ReadAsStringAsync());
        var client = await PostAsync<IdName>("/api/clients", new { LastName = "Group" + suffix, FirstName = "Pat" });
        var start = FixedToday.AddDays(-10);
        var end = start.AddDays(2);
        return await PostAsync<BookingDto>("/api/bookings", new
        {
            Year = start.Year,
            ClientId = client.Id,
            RoomId = room.Id,
            ArrivalDate = start.ToString("yyyy-MM-dd"),
            DepartureDate = end.ToString("yyyy-MM-dd"),
            Status = "Confirmed",
            ExpectedGuestCount = 1,
            GroupCode = group,
            GroupName = group
        });
    }

    private sealed record RoomDto(string? Id, string? Name);
    private sealed record IdName(string? Id, string? Name);

    private async Task<T> PostAsync<T>(string path, object body)
    {
        var response = await _client.PostAsJsonAsync(path, body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, path + " " + (int)response.StatusCode + " " + text);
        return JsonSerializer.Deserialize<T>(text, Json)!;
    }
}
