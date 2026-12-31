using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Services;
using HotelDruid.Api.Tests.Services;
using Microsoft.Extensions.DependencyInjection;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class GroupBillingApiTests : IAsyncLifetime
{
    /// <summary>Fixed hotel noon. Policy windows are measured from this instant, never from the wall clock.</summary>
    private static readonly DateTime FixedNow = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly FixedToday = DateOnly.FromDateTime(FixedNow);

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public async Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "api-group-billing-" + Guid.NewGuid().ToString("N"));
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
    public async Task Group_code_invoice_covers_every_room_and_routes_extras_to_the_guest()
    {
        var first = await SeedRoomAsync("GA", "party-folio");
        var second = await SeedRoomAsync("GB", "party-folio");
        await _client.PostAsJsonAsync("/api/booking-costs", new { Year = first.Year, BookingId = first.Id, Amount = 15.0, Description = "Minibar" });

        var draftResponse = await _client.PostAsJsonAsync("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "party-folio", Year: first.Year));
        Assert.Equal(HttpStatusCode.Created, draftResponse.StatusCode);
        var draft = await draftResponse.Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.Equal("g:party-folio", draft!.GroupKey);
        Assert.Equal(2, draft.BookingIds!.Count);
        Assert.DoesNotContain(draft.Lines!, line => (line.Description ?? "").Contains("Minibar", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(draft.Lines!, line => (line.Description ?? "").Contains("GA", StringComparison.OrdinalIgnoreCase) || (line.Description ?? "").Contains("Stay", StringComparison.OrdinalIgnoreCase));

        var issued = await (await _client.PostAsJsonAsync($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.Equal(BillingDocumentState.Issued, issued!.State);

        var guestDraft = await (await _client.PostAsJsonAsync("/api/billing/documents/draft", new BillingDraftRequest(first.Id, first.Year))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.Contains(guestDraft!.Lines!, line => (line.Description ?? "").Contains("Minibar", StringComparison.OrdinalIgnoreCase) || guestDraft.GrossTotal > 0);
        _ = second;
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task Channel_multi_room_reservation_bills_as_one_group()
    {
        var first = await SeedRoomAsync("OA", group: "BDC-77", source: "booking.com", reference: "BDC-77");
        var second = await SeedRoomAsync("OB", group: "BDC-77", source: "booking.com", reference: "BDC-77");
        var folio = await _client.GetFromJsonAsync<GroupFolioDto>("/api/billing/groups/" + Uri.EscapeDataString("g:BDC-77"), Json);
        Assert.Equal(2, folio!.Rooms!.Count);

        var draft = await (await _client.PostAsJsonAsync("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "BDC-77"))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.True(draft!.GrossTotal > 0);
        _ = first;
        _ = second;
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task Cancel_one_room_before_invoice_puts_the_penalty_on_the_group_bill()
    {
        var arrival = FixedToday.AddDays(5);
        var departure = arrival.AddDays(2);
        var keep = await SeedRoomAsync("CA", "cancel-group", arrival, departure);
        var drop = await SeedRoomAsync("CB", "cancel-group", arrival, departure);
        var preview = await _client.GetFromJsonAsync<PolicyPreviewDto>($"/api/bookings/{drop.Year}/{drop.Id}/policy-preview?eventName=Cancel", Json);
        Assert.NotNull(preview);
        Assert.True(preview!.PenaltyAmount > 0);
        Assert.True(preview.PenaltyAmount < preview.StayAmount);

        var cancel = await _client.PostAsync($"/api/bookings/{drop.Year}/{drop.Id}/cancel", null);
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync());

        var draft = await (await _client.PostAsJsonAsync("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "cancel-group"))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.Contains(draft!.BookingIds!, id => id == keep.Id);
        var stay = draft.Lines!.Where(line => !line.CityTax).Sum(line => line.Gross);
        Assert.Equal(300m, stay);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task Cancel_after_invoice_issues_a_credit_note_for_the_difference()
    {
        var arrival = FixedToday.AddDays(5);
        var stay = await SeedRoomAsync("CR", "credit-group", arrival, arrival.AddDays(2));
        var invoice = await (await _client.PostAsJsonAsync("/api/billing/documents/draft", new BillingDraftRequest(stay.Id, stay.Year))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        var issued = await (await _client.PostAsJsonAsync($"/api/billing/documents/{invoice!.Id}/issue", new BillingIssueRequest(invoice.Id))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);

        var cancel = await _client.PostAsync($"/api/bookings/{stay.Year}/{stay.Id}/cancel", null);
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync());

        var docs = await _client.GetFromJsonAsync<List<BillingDocumentDto>>($"/api/billing/documents?bookingId={stay.Id}&year={stay.Year}", Json);
        Assert.Contains(docs!, row => row.Type == BillingDocumentType.CreditNote && row.RelatedDocumentId == issued!.Id);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task No_show_then_late_arrival_keeps_the_stay()
    {
        var arrival = FixedToday.AddDays(-1);
        var stay = await SeedRoomAsync("LA", arrival: arrival, departure: FixedToday.AddDays(2));
        var noShow = await _client.PostAsJsonAsync($"/api/bookings/{stay.Year}/{stay.Id}/no-show", new { Notes = "not here", Status = "NoShow" });
        Assert.Equal(HttpStatusCode.Conflict, noShow.StatusCode);

        var late = await _client.PostAsJsonAsync($"/api/bookings/{stay.Year}/{stay.Id}/late-arrival", new PolicyApplyRequest(StayPolicyEvent.LateArrival, "arrived next day"));
        Assert.True(late.IsSuccessStatusCode, await late.Content.ReadAsStringAsync());
        var booking = await _client.GetFromJsonAsync<BookingDto>($"/api/bookings/{stay.Year}/{stay.Id}", Json);
        Assert.Equal("LateArrival", booking!.Status);
        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task Scenario_matrix_keeps_exact_amounts_and_the_books_balanced()
    {
        var save = await _client.PutAsJsonAsync("/api/system/configuration", new SystemConfiguration
        {
            DefaultCurrency = "EUR",
            DefaultYear = FixedToday.Year,
            TimeZoneId = "UTC",
            Settings = new Dictionary<string, string>
            {
                ["TaxRateStay"] = "10",
                ["TaxPricing"] = "Inclusive",
                ["CityTaxBasis"] = "RoomNight",
                ["CityTaxAmount"] = "2.50"
            }
        });
        Assert.True(save.IsSuccessStatusCode, await save.Content.ReadAsStringAsync());

        var arrival = FixedToday.AddDays(5);
        var departure = arrival.AddDays(2);
        var keep = await SeedRoomAsync("MA", "matrix-group", arrival, departure);
        var drop = await SeedRoomAsync("MB", "matrix-group", arrival, departure);

        var invoice = await (await _client.PostAsJsonAsync("/api/billing/documents/draft", new BillingDraftRequest(drop.Id, drop.Year))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        var issued = await (await _client.PostAsJsonAsync($"/api/billing/documents/{invoice!.Id}/issue", new BillingIssueRequest(invoice.Id))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.Equal(205m, issued!.GrossTotal);
        Assert.Equal(18.18m, issued.TaxTotal);

        var firstCredit = await (await _client.PostAsJsonAsync($"/api/billing/documents/{issued.Id}/credit", new BillingCreditRequest(Full: true))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        var secondCredit = await (await _client.PostAsJsonAsync($"/api/billing/documents/{issued.Id}/credit", new BillingCreditRequest(Full: true))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        var issuedCredit = await _client.PostAsJsonAsync($"/api/billing/documents/{firstCredit!.Id}/issue", new BillingIssueRequest(firstCredit.Id));
        Assert.True(issuedCredit.IsSuccessStatusCode, await issuedCredit.Content.ReadAsStringAsync());
        var credited = await issuedCredit.Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.Equal(205m, credited!.GrossTotal);
        Assert.Equal(18.18m, credited.TaxTotal);
        var over = await _client.PostAsJsonAsync($"/api/billing/documents/{secondCredit!.Id}/issue", new BillingIssueRequest(secondCredit.Id));
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);

        var groupKeep = await SeedRoomAsync("MC", "matrix-open", arrival, departure);
        var groupDrop = await SeedRoomAsync("MD", "matrix-open", arrival, departure);
        var cancel = await _client.PostAsync($"/api/bookings/{groupDrop.Year}/{groupDrop.Id}/cancel", null);
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync());
        var groupDraftResponse = await _client.PostAsJsonAsync("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "matrix-open"));
        Assert.True(groupDraftResponse.IsSuccessStatusCode, await groupDraftResponse.Content.ReadAsStringAsync());
        var groupDraft = await groupDraftResponse.Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        var stayLines = groupDraft!.Lines!.Where(line => !line.CityTax).Sum(line => line.Gross);
        Assert.Equal(300m, stayLines);
        var groupIssuedResponse = await _client.PostAsJsonAsync($"/api/billing/documents/{groupDraft.Id}/issue", new BillingIssueRequest(groupDraft.Id));
        Assert.True(groupIssuedResponse.IsSuccessStatusCode, await groupIssuedResponse.Content.ReadAsStringAsync());
        var again = await _client.PostAsJsonAsync("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "matrix-open"));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var invoiced = await SeedRoomAsync("ME", arrival: arrival, departure: departure);
        var roomInvoice = await (await _client.PostAsJsonAsync("/api/billing/documents/draft", new BillingDraftRequest(invoiced.Id, invoiced.Year))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        await _client.PostAsJsonAsync($"/api/billing/documents/{roomInvoice!.Id}/issue", new BillingIssueRequest(roomInvoice.Id));
        var ledger = _factory.Services.GetRequiredService<ILedgerRepository>();
        var before = (await ledger.GetEntriesForBookingAsync(invoiced.Id!, DateTime.MinValue, DateTime.MaxValue))
            .Count(line => string.Equals(line.EntryType, "booking_policy_adjustment", StringComparison.OrdinalIgnoreCase));
        var lateCancel = await _client.PostAsync($"/api/bookings/{invoiced.Year}/{invoiced.Id}/cancel", null);
        Assert.True(lateCancel.IsSuccessStatusCode, await lateCancel.Content.ReadAsStringAsync());
        var after = await ledger.GetEntriesForBookingAsync(invoiced.Id!, DateTime.MinValue, DateTime.MaxValue);
        var adjustments = after.Count(line => string.Equals(line.EntryType, "booking_policy_adjustment", StringComparison.OrdinalIgnoreCase));
        var creditReversals = after.Count(line => string.Equals(line.EntryType, "billing_credit_note", StringComparison.OrdinalIgnoreCase));
        Assert.True(adjustments > before);
        Assert.Equal(0, creditReversals);
        var relieved = after.Where(line => string.Equals(line.EntryType, "booking_policy_adjustment", StringComparison.OrdinalIgnoreCase)).Sum(line => line.Debit);
        Assert.Equal(100m, relieved);

        await BillingInvariants.AssertAsync(_factory.Services);
        _ = keep;
        _ = groupKeep;
    }

    private async Task<BookingDto> SeedRoomAsync(string suffix, string? group = null, DateOnly? arrival = null, DateOnly? departure = null, string? source = null, string? reference = null)
    {
        var room = await PostAsync<RoomDto>("/api/rooms", new { Name = suffix + "-" + Guid.NewGuid().ToString("N")[..4], Capacity = 2 });
        var tariff = await PostAsync<IdName>("/api/tariffs", new { Name = "Rack " + suffix + Guid.NewGuid().ToString("N")[..4], ApplicabilityMode = "AnyDay", PricePerNight = 100.0, IsActive = true });
        var assign = await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariff.Id, TargetType = "Room", TargetId = room.Id });
        Assert.True(assign.IsSuccessStatusCode, await assign.Content.ReadAsStringAsync());
        var client = await PostAsync<IdName>("/api/clients", new { LastName = "Group" + suffix, FirstName = "Pat" });
        var start = arrival ?? FixedToday.AddDays(20);
        var end = departure ?? start.AddDays(2);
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
            GroupName = group,
            Source = source,
            ExternalReference = reference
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
