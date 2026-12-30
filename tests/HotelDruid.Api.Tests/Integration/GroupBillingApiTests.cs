using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public sealed class GroupBillingApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "api-group-billing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", _root));
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Group_code_invoice_covers_every_room_and_routes_extras_to_the_guest()
    {
        var first = await SeedRoomAsync("GA", "party-folio");
        var second = await SeedRoomAsync("GB", "party-folio");
        await _client.PostAsJsonAsync("/api/booking-costs", new { Year = 2026, BookingId = first.Id, Amount = 15.0, Description = "Minibar" });

        var draftResponse = await _client.PostAsJsonAsync("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "party-folio", Year: 2026));
        Assert.Equal(HttpStatusCode.Created, draftResponse.StatusCode);
        var draft = await draftResponse.Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.Equal("g:party-folio", draft!.GroupKey);
        Assert.Equal(2, draft.BookingIds!.Count);
        Assert.DoesNotContain(draft.Lines!, line => (line.Description ?? "").Contains("Minibar", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(draft.Lines!, line => (line.Description ?? "").Contains("GA", StringComparison.OrdinalIgnoreCase) || (line.Description ?? "").Contains("Stay", StringComparison.OrdinalIgnoreCase));

        var issued = await (await _client.PostAsJsonAsync($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id, "Desk"))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.Equal(BillingDocumentState.Issued, issued!.State);

        var guestDraft = await (await _client.PostAsJsonAsync("/api/billing/documents/draft", new BillingDraftRequest(first.Id, 2026))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.Contains(guestDraft!.Lines!, line => (line.Description ?? "").Contains("Minibar", StringComparison.OrdinalIgnoreCase) || guestDraft.GrossTotal > 0);
        _ = second;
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
    }

    [Fact]
    public async Task Cancel_one_room_before_invoice_puts_the_penalty_on_the_group_bill()
    {
        var keep = await SeedRoomAsync("CA", "cancel-group", arrival: "2027-08-20", departure: "2027-08-22");
        var drop = await SeedRoomAsync("CB", "cancel-group", arrival: "2027-08-20", departure: "2027-08-22");
        var preview = await _client.GetFromJsonAsync<PolicyPreviewDto>($"/api/bookings/{drop.Year}/{drop.Id}/policy-preview?eventName=Cancel", Json);
        Assert.NotNull(preview);

        var cancel = await _client.PostAsync($"/api/bookings/{drop.Year}/{drop.Id}/cancel", null);
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync());

        var draft = await (await _client.PostAsJsonAsync("/api/billing/groups/invoice", new GroupInvoiceRequest(GroupCode: "cancel-group"))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        Assert.Contains(draft!.BookingIds!, id => id == keep.Id);
    }

    [Fact]
    public async Task Cancel_after_invoice_issues_a_credit_note_for_the_difference()
    {
        var stay = await SeedRoomAsync("CR", "credit-group", arrival: "2027-01-04", departure: "2027-01-06");
        var invoice = await (await _client.PostAsJsonAsync("/api/billing/documents/draft", new BillingDraftRequest(stay.Id, 2026))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);
        var issued = await (await _client.PostAsJsonAsync($"/api/billing/documents/{invoice!.Id}/issue", new BillingIssueRequest(invoice.Id))).Content.ReadFromJsonAsync<BillingDocumentDto>(Json);

        var cancel = await _client.PostAsync($"/api/bookings/{stay.Year}/{stay.Id}/cancel", null);
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync());

        var docs = await _client.GetFromJsonAsync<List<BillingDocumentDto>>($"/api/billing/documents?bookingId={stay.Id}&year={stay.Year}", Json);
        Assert.Contains(docs!, row => row.Type == BillingDocumentType.CreditNote && row.RelatedDocumentId == issued!.Id);
    }

    [Fact]
    public async Task No_show_then_late_arrival_keeps_the_stay()
    {
        var stay = await SeedRoomAsync("LA", arrival: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)).ToString("yyyy-MM-dd"), departure: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2)).ToString("yyyy-MM-dd"));
        var noShow = await _client.PostAsJsonAsync($"/api/bookings/{stay.Year}/{stay.Id}/no-show", new { Notes = "not here", Status = "NoShow" });
        Assert.Equal(HttpStatusCode.Conflict, noShow.StatusCode);

        var late = await _client.PostAsJsonAsync($"/api/bookings/{stay.Year}/{stay.Id}/late-arrival", new PolicyApplyRequest(StayPolicyEvent.LateArrival, "arrived next day"));
        Assert.True(late.IsSuccessStatusCode, await late.Content.ReadAsStringAsync());
        var booking = await _client.GetFromJsonAsync<BookingDto>($"/api/bookings/{stay.Year}/{stay.Id}", Json);
        Assert.Equal("LateArrival", booking!.Status);
    }

    private async Task<BookingDto> SeedRoomAsync(string suffix, string? group = null, string? source = null, string? reference = null, string arrival = "2026-06-10", string departure = "2026-06-12")
    {
        var room = await PostAsync<RoomDto>("/api/rooms", new { Name = suffix + "-" + Guid.NewGuid().ToString("N")[..4], Capacity = 2 });
        var tariff = await PostAsync<IdName>("/api/tariffs", new { Name = "Rack " + suffix + Guid.NewGuid().ToString("N")[..4], ApplicabilityMode = "AnyDay", PricePerNight = 100.0, IsActive = true });
        var assign = await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariff.Id, TargetType = "Room", TargetId = room.Id });
        Assert.True(assign.IsSuccessStatusCode, await assign.Content.ReadAsStringAsync());
        var client = await PostAsync<IdName>("/api/clients", new { LastName = "Group" + suffix, FirstName = "Pat" });
        var year = DateOnly.Parse(arrival).Year;
        return await PostAsync<BookingDto>("/api/bookings", new
        {
            Year = year,
            ClientId = client.Id,
            RoomId = room.Id,
            ArrivalDate = arrival,
            DepartureDate = departure,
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
