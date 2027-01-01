using System.IO.Compression;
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
public sealed partial class PrivacyApiTests : IAsyncLifetime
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
    public async Task FindSubjects_DataMap_and_Export_Json_and_CsvZip_are_complete_and_never_invent_empty_fields()
    {
        await StartAsync(new DateTime(2026, 6, 10, 10, 0, 0, DateTimeKind.Utc), registrationStandard: GuestRegistration.GermanyId);
        var (clientId, bookingId, invoiceId) = await SeedGuestWithStayInvoiceAndRegistrationAsync(
            firstName: "Elena", lastName: "Rossi", email: "elena.rossi@example.test",
            phone: "+41791234567", documentNumber: "AA9988776", street: null);

        // Find by name, email, phone, and document number
        foreach (var query in new[] { "Elena", "elena.rossi@example.test", "+41791234567", "AA9988776" })
        {
            var found = await _client.GetFromJsonAsync<List<PrivacySubjectMatchDto>>($"/api/privacy/subjects?q={Uri.EscapeDataString(query)}", Json);
            Assert.NotNull(found);
            Assert.Contains(found, m => m.SubjectId == "client:" + clientId && m.ClientId == clientId);
        }

        // Data map covers client, booking, guest registration, folio, invoice, ledger
        var map = await _client.GetFromJsonAsync<PrivacyDataMapDto>($"/api/privacy/subjects/client:{clientId}/data-map", Json);
        Assert.NotNull(map);
        Assert.Equal("client:" + clientId, map.SubjectId);
        Assert.NotNull(map.Client);
        Assert.Equal("Elena", map.Client!.FirstName);
        Assert.Equal("Rossi", map.Client.LastName);
        Assert.Null(map.Client.Street); // empty stays empty, never placeholder!
        Assert.Null(map.Client.City);

        var categories = map.Locations.Select(l => l.Category).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains(PrivacyRecordCategory.ClientProfile, categories);
        Assert.Contains(PrivacyRecordCategory.Booking, categories);
        Assert.Contains(PrivacyRecordCategory.GuestRegistration, categories);
        Assert.Contains(PrivacyRecordCategory.Invoice, categories);
        Assert.Contains(PrivacyRecordCategory.Ledger, categories);

        // Invoice location carries core:invoice-retention hold until +10 years
        var invLoc = Assert.Single(map.Locations, l => l.Category == PrivacyRecordCategory.Invoice && l.RecordId == invoiceId);
        Assert.True(invLoc.HasLegalHold);
        Assert.Equal(PrivacyEraseAction.Retain, invLoc.ProposedEraseAction);
        Assert.Contains(invLoc.Holds, h => h.RuleId == "core:invoice-retention" && h.RetainUntil == new DateOnly(2036, 6, 10));

        // Guest registration carries core:guest-registration hold for Germany (1 year after departure 2026-06-05 -> 2027-06-05)
        var regLoc = Assert.Single(map.Locations, l => l.Category == PrivacyRecordCategory.GuestRegistration);
        Assert.True(regLoc.HasLegalHold);
        Assert.Contains(regLoc.Holds, h => h.RuleId == "core:guest-registration" && h.RetainUntil == new DateOnly(2027, 6, 5));

        // JSON export
        var jsonResp = await _client.GetAsync($"/api/privacy/subjects/client:{clientId}/export?format=json");
        Assert.Equal(HttpStatusCode.OK, jsonResp.StatusCode);
        Assert.Contains("application/json", jsonResp.Content.Headers.ContentType?.MediaType ?? "");
        using var doc = JsonDocument.Parse(await jsonResp.Content.ReadAsStringAsync());
        Assert.Equal("hoteldruid-gdpr-export-v1", doc.RootElement.GetProperty("metadata").GetProperty("format").GetString());
        Assert.Equal("Elena", doc.RootElement.GetProperty("client").GetProperty("firstName").GetString());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("client").GetProperty("street").ValueKind);
        Assert.True(doc.RootElement.GetProperty("bookings").GetArrayLength() >= 1);
        Assert.True(doc.RootElement.GetProperty("billingDocuments").GetArrayLength() >= 1);

        // CSV ZIP export
        var csvResp = await _client.GetAsync($"/api/privacy/subjects/client:{clientId}/export?format=csv");
        Assert.Equal(HttpStatusCode.OK, csvResp.StatusCode);
        Assert.Equal("application/zip", csvResp.Content.Headers.ContentType?.MediaType);
        using var zip = new ZipArchive(await csvResp.Content.ReadAsStreamAsync(), ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("summary.csv"));
        Assert.NotNull(zip.GetEntry("client.csv"));
        Assert.NotNull(zip.GetEntry("bookings.csv"));
        Assert.NotNull(zip.GetEntry("billing_documents.csv"));
        Assert.NotNull(zip.GetEntry("retention_holds.csv"));
        using (var reader = new StreamReader(zip.GetEntry("client.csv")!.Open()))
        {
            var csvText = await reader.ReadToEndAsync();
            Assert.Contains("Elena", csvText);
            Assert.Contains("elena.rossi@example.test", csvText);
            Assert.DoesNotContain("Via Roma", csvText);
        }

        // Exports were logged in privacy_requests
        var reqs = await _client.GetFromJsonAsync<List<PrivacyRequestLogDto>>("/api/privacy/requests?type=export", Json);
        Assert.NotNull(reqs);
        Assert.Equal(2, reqs.Count);
        Assert.All(reqs, r => Assert.Equal(PrivacyRequestStatus.Completed, r.Status));
    }

    [Fact]
    public async Task Rectify_updates_client_without_mutating_issued_snapshot_and_logs_request()
    {
        await StartAsync(new DateTime(2026, 6, 10, 10, 0, 0, DateTimeKind.Utc));
        var (clientId, _, invoiceId) = await SeedGuestWithStayInvoiceAndRegistrationAsync(
            firstName: "Marco", lastName: "Bianchi", email: "old@example.test",
            phone: "+3902111111", documentNumber: "ID111", street: "Via Vecchia 1");

        var mapBefore = await _client.GetFromJsonAsync<PrivacyDataMapDto>($"/api/privacy/subjects/client:{clientId}/data-map", Json);
        Assert.NotNull(mapBefore?.Client);

        var updatedFields = mapBefore!.Client! with
        {
            FirstName = "Marco",
            LastName = "Bianchi-Verdi",
            Emails = ["new@example.test"],
            Street = "Via Nuova 5"
        };

        var rectResp = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{clientId}/rectify",
            new PrivacyRectifyRequest(updatedFields, Reason: "Guest correction"));
        Assert.Equal(HttpStatusCode.OK, rectResp.StatusCode);
        var rect = await rectResp.Content.ReadFromJsonAsync<PrivacyRectifyResultDto>(Json);
        Assert.NotNull(rect);
        Assert.Contains("LastName", rect.UpdatedFields);
        Assert.Contains("Emails", rect.UpdatedFields);
        Assert.Contains("Street", rect.UpdatedFields);

        // Client reflects updated values
        var mapAfter = await _client.GetFromJsonAsync<PrivacyDataMapDto>($"/api/privacy/subjects/client:{clientId}/data-map", Json);
        Assert.Equal("Bianchi-Verdi", mapAfter!.Client!.LastName);
        Assert.Contains("new@example.test", mapAfter.Client.Emails!);
        Assert.Equal("Via Nuova 5", mapAfter.Client.Street);

        // Issued invoice snapshot in billing_issued stays immutable
        var store = _factory.Services.GetRequiredService<IKeyValueStore>();
        var issued = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, invoiceId);
        Assert.NotNull(issued);
        Assert.Contains("Bianchi", issued!.Payer?.Name ?? "");
        Assert.DoesNotContain("Bianchi-Verdi", issued.Payer?.Name ?? "");
    }

    [Fact]
    public async Task Erase_with_legal_holds_retains_invoice_anonymizes_client_keeps_invariants_and_is_idempotent()
    {
        await StartAsync(new DateTime(2026, 6, 10, 10, 0, 0, DateTimeKind.Utc));
        var (clientId, bookingId, invoiceId) = await SeedGuestWithStayInvoiceAndRegistrationAsync(
            firstName: "Lukas", lastName: "Meyer", email: "lukas.meyer@example.test",
            phone: "+49170123456", documentNumber: "DE887766", street: "Hauptstr 10");

        // Preview shows invoice & ledger retained, client anonymized (since retained records reference clientId)
        var preview = await _client.GetFromJsonAsync<PrivacyErasePreviewDto>($"/api/privacy/subjects/client:{clientId}/erase/preview", Json);
        Assert.NotNull(preview);
        Assert.True(preview.RetainCount >= 2); // issued invoice + ledger
        Assert.Contains(preview.Items, i => i.Collection == BillingService.DocumentCollection && i.RecordId == invoiceId && i.Action == PrivacyEraseAction.Retain);
        Assert.Contains(preview.Items, i => i.Collection == "clients" && i.RecordId == clientId && i.Action == PrivacyEraseAction.Anonymize);

        // Confirm=false is rejected
        var unconfirmed = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{clientId}/erase", new PrivacyEraseRequest(Confirm: false));
        Assert.Equal(HttpStatusCode.BadRequest, unconfirmed.StatusCode);

        var initialStore = _factory.Services.GetRequiredService<IKeyValueStore>();
        var issuedBefore = JsonSerializer.Serialize(await initialStore.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, invoiceId));
        var exported = await _client.GetAsync($"/api/privacy/subjects/client:{clientId}/export?format=json");
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);

        // First erase executes staged anonymization while preserving issued invoice & ledger
        var erase1Resp = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{clientId}/erase",
            new PrivacyEraseRequest(Confirm: true, Reason: "GDPR Art. 17"));
        Assert.Equal(HttpStatusCode.OK, erase1Resp.StatusCode);
        var erase1 = await erase1Resp.Content.ReadFromJsonAsync<PrivacyEraseResultDto>(Json);
        Assert.NotNull(erase1);
        Assert.False(erase1.IdempotentNoOp);
        Assert.True(erase1.AnonymizedCount >= 1);
        Assert.True(erase1.RetainedCount >= 2);

        // The client remains as a clearly marked anonymous identity; other personal data is empty.
        var store = _factory.Services.GetRequiredService<IKeyValueStore>();
        var storedClient = await store.GetAsync<ClientStorageModel>("clients", clientId);
        var reference = AnonymousGuest.Reference(clientId);
        var marker = $"Anonymous guest ({reference})";
        Assert.NotNull(storedClient);
        Assert.True(storedClient!.PrivacyErased);
        Assert.Equal(reference, storedClient.AnonymousReference);
        Assert.Matches("^ANON-[A-F0-9]{8}$", reference);
        Assert.Null(storedClient.FirstName);
        Assert.Equal(marker, storedClient.LastName);
        Assert.Null(storedClient.Email);
        Assert.True(storedClient.Emails is null || storedClient.Emails.Count == 0);
        Assert.Null(storedClient.Phone);
        Assert.Null(storedClient.DocumentNumber);
        Assert.Null(storedClient.Street);
        Assert.Null(storedClient.DateOfBirth);
        Assert.Null(storedClient.Notes);

        // Issued invoice snapshot is untouched and still refers to the same booking.
        var issuedJson = JsonSerializer.Serialize(await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, invoiceId));
        var issued = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, invoiceId);
        Assert.Equal(issuedBefore, issuedJson);
        Assert.NotNull(issued);
        Assert.True(issued!.GrossTotal > 0);
        Assert.Contains("Meyer", issued.Payer?.Name ?? "");

        var booking = await _client.GetFromJsonAsync<HotelDruid.Shared.BookingDto>($"/api/bookings/by-id/{bookingId}", Json);
        Assert.Equal(clientId, booking!.ClientId);
        Assert.Null(booking.Notes);
        var invoice = await store.GetAsync<BillingDocumentStorage>(BillingService.DocumentCollection, invoiceId);
        Assert.Equal(bookingId, invoice!.BookingId);

        foreach (var query in new[] { "Anonymous guest", reference, "Anonymer Gast", "Huésped anónimo", "Ospite anonimo" })
        {
            var clients = await _client.GetFromJsonAsync<List<ClientFullDto>>($"/api/clients?lastName={Uri.EscapeDataString(query)}", Json);
            Assert.Contains(clients!, c => c.Id == clientId && c.LastName == marker);
            var subjects = await _client.GetFromJsonAsync<List<PrivacySubjectMatchDto>>($"/api/privacy/subjects?q={Uri.EscapeDataString(query)}", Json);
            Assert.Contains(subjects!, m => m.ClientId == clientId && m.DisplayName == marker);
        }

        var oldName = await _client.GetFromJsonAsync<List<PrivacySubjectMatchDto>>("/api/privacy/subjects?q=lukas.meyer@example.test", Json);
        Assert.DoesNotContain(oldName!, m => m.ClientId == clientId);

        var map = await _client.GetFromJsonAsync<PrivacyDataMapDto>($"/api/privacy/subjects/client:{clientId}/data-map", Json);
        Assert.True(map!.PrivacyErased);
        Assert.Equal(reference, map.AnonymousReference);
        Assert.Equal(marker, map.DisplayName);

        var requests = await _client.GetFromJsonAsync<List<PrivacyRequestLogDto>>("/api/privacy/requests", Json);
        var subjectRequests = requests!.Where(r => r.SubjectId == "client:" + clientId).ToList();
        Assert.Equal(2, subjectRequests.Count);
        Assert.All(subjectRequests, r => Assert.Equal(marker, r.SubjectSummary));

        var editClient = await _client.PutAsJsonAsync($"/api/clients/{clientId}", new { LastName = "Meyer", Email = "lukas.meyer@example.test" });
        Assert.Equal(HttpStatusCode.Conflict, editClient.StatusCode);
        var rectify = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{clientId}/rectify",
            new PrivacyRectifyRequest(new PrivacyClientFieldsDto(LastName: "Meyer"), Reason: "Try to restore"));
        Assert.Equal(HttpStatusCode.BadRequest, rectify.StatusCode);

        // Second erase is an idempotent no-op
        var erase2Resp = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{clientId}/erase",
            new PrivacyEraseRequest(Confirm: true, Reason: "Repeat call"));
        Assert.Equal(HttpStatusCode.OK, erase2Resp.StatusCode);
        var erase2 = await erase2Resp.Content.ReadFromJsonAsync<PrivacyEraseResultDto>(Json);
        Assert.NotNull(erase2);
        Assert.True(erase2.IdempotentNoOp);
        Assert.Equal(0, erase2.DeletedCount);
        Assert.Equal(0, erase2.AnonymizedCount);
        var repeated = await store.GetAsync<ClientStorageModel>("clients", clientId);
        Assert.Equal(marker, repeated!.LastName);
        Assert.Equal(storedClient.PrivacyErasedUtc, repeated.PrivacyErasedUtc);
        Assert.Equal(issuedBefore, JsonSerializer.Serialize(await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, invoiceId)));

        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task Erase_without_legal_holds_replaces_unreferenced_client_with_anonymous_guest()
    {
        await StartAsync(new DateTime(2026, 6, 10, 10, 0, 0, DateTimeKind.Utc));
        var client = await PostAsync<IdName>("/api/clients", new
        {
            FirstName = "Anna", LastName = "Solo", Email = "anna.solo@example.test", Language = "en"
        });

        var preview = await _client.GetFromJsonAsync<PrivacyErasePreviewDto>($"/api/privacy/subjects/client:{client.Id}/erase/preview", Json);
        Assert.NotNull(preview);
        Assert.Equal(0, preview.DeleteCount);
        Assert.Equal(1, preview.AnonymizeCount);
        Assert.Equal(0, preview.RetainCount);

        var eraseResp = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{client.Id}/erase", new PrivacyEraseRequest(Confirm: true));
        Assert.Equal(HttpStatusCode.OK, eraseResp.StatusCode);
        var erase = await eraseResp.Content.ReadFromJsonAsync<PrivacyEraseResultDto>(Json);
        Assert.Equal(0, erase!.DeletedCount);
        Assert.Equal(1, erase.AnonymizedCount);

        var marker = AnonymousGuest.Format(AnonymousGuest.Reference(client.Id));
        var getAfter = await _client.GetFromJsonAsync<PrivacyDataMapDto>($"/api/privacy/subjects/client:{client.Id}/data-map", Json);
        Assert.True(getAfter!.PrivacyErased);
        Assert.Equal(marker, getAfter.DisplayName);
        Assert.Null(getAfter.Client!.FirstName);
        Assert.Equal(marker, getAfter.Client.LastName);

        var listed = (await _client.GetFromJsonAsync<List<ClientFullDto>>("/api/clients", Json))!;
        Assert.Contains(listed, c => c.Id == client.Id && c.LastName == marker);
        Assert.DoesNotContain("Anna", JsonSerializer.Serialize(listed));
        Assert.DoesNotContain("anna.solo@example.test", JsonSerializer.Serialize(listed));

        var repeat = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{client.Id}/erase", new PrivacyEraseRequest(Confirm: true));
        Assert.True((await repeat.Content.ReadFromJsonAsync<PrivacyEraseResultDto>(Json))!.IdempotentNoOp);
    }

    [Fact]
    public async Task Erase_after_retention_expires_anonymizes_working_copy_while_keeping_issued_snapshot_and_invariants()
    {
        await StartAsync(new DateTime(2026, 6, 10, 10, 0, 0, DateTimeKind.Utc));
        var (clientId, bookingId, invoiceId) = await SeedGuestWithStayInvoiceAndRegistrationAsync(
            firstName: "Clara", lastName: "Old", email: "clara@example.test",
            phone: "+410000000", documentNumber: "CH123", street: "Bahnhofstr 1");

        // Advance clock 11 years past 10-year invoice retention
        _clock.UtcNow = new DateTime(2037, 7, 1, 10, 0, 0, DateTimeKind.Utc);

        var preview = await _client.GetFromJsonAsync<PrivacyErasePreviewDto>($"/api/privacy/subjects/client:{clientId}/erase/preview", Json);
        Assert.NotNull(preview);
        var invItem = Assert.Single(preview.Items, i => i.Collection == BillingService.DocumentCollection && i.RecordId == invoiceId);
        Assert.Equal(PrivacyEraseAction.Anonymize, invItem.Action);
        Assert.Empty(invItem.Holds);

        var issuedBefore = JsonSerializer.Serialize(await _factory.Services.GetRequiredService<IKeyValueStore>()
            .GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, invoiceId));
        var eraseResp = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{clientId}/erase", new PrivacyEraseRequest(Confirm: true));
        Assert.Equal(HttpStatusCode.OK, eraseResp.StatusCode);

        var store = _factory.Services.GetRequiredService<IKeyValueStore>();
        var workingDoc = await store.GetAsync<BillingDocumentStorage>(BillingService.DocumentCollection, invoiceId);
        Assert.NotNull(workingDoc);
        var marker = AnonymousGuest.Format(AnonymousGuest.Reference(clientId));
        Assert.Equal(marker, workingDoc!.Payer?.Name);
        Assert.Equal(bookingId, workingDoc.BookingId);
        Assert.True(workingDoc.GrossTotal > 0);
        var issued = await store.GetAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection, invoiceId);
        Assert.Equal(issuedBefore, JsonSerializer.Serialize(issued));
        Assert.Contains("Old", issued!.Payer?.Name ?? "");

        var repeat = await _client.PostAsJsonAsync($"/api/privacy/subjects/client:{clientId}/erase", new PrivacyEraseRequest(Confirm: true));
        var repeated = await repeat.Content.ReadFromJsonAsync<PrivacyEraseResultDto>(Json);
        Assert.True(repeated!.IdempotentNoOp);

        await BillingInvariants.AssertAsync(_factory.Services);
    }

    [Fact]
    public async Task RequestLog_computes_one_month_due_date_and_overdue_on_read_using_injected_clock()
    {
        await StartAsync(new DateTime(2026, 6, 1, 9, 0, 0, DateTimeKind.Utc));

        var created = await PostAsync<PrivacyRequestLogDto>("/api/privacy/requests", new PrivacyRequestCreateDto(
            Type: PrivacyRequestType.Access,
            SubjectId: "client:demo-1",
            SubjectSummary: "Demo Guest",
            Notes: "Requested by email"));

        Assert.Equal(new DateOnly(2026, 6, 1), created.RequestedDate);
        Assert.Equal(new DateOnly(2026, 7, 1), created.DueDate);
        Assert.False(created.IsOverdue);
        Assert.Equal(30, created.DaysUntilDue);

        // Advance clock past due date (2026-07-03): overdue is computed on read without any background timer
        _clock.UtcNow = new DateTime(2026, 7, 3, 9, 0, 0, DateTimeKind.Utc);

        var overdueList = await _client.GetFromJsonAsync<List<PrivacyRequestLogDto>>("/api/privacy/requests?status=overdue", Json);
        Assert.NotNull(overdueList);
        var overdue = Assert.Single(overdueList, r => r.Id == created.Id);
        Assert.True(overdue.IsOverdue);
        Assert.Equal(-2, overdue.DaysUntilDue);

        // Completing the request clears overdue flag
        var updateResp = await _client.PutAsJsonAsync($"/api/privacy/requests/{created.Id}",
            new PrivacyRequestUpdateDto(Status: PrivacyRequestStatus.Completed, ActionSummary: "Delivered export"));
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        var completed = await updateResp.Content.ReadFromJsonAsync<PrivacyRequestLogDto>(Json);
        Assert.NotNull(completed);
        Assert.False(completed!.IsOverdue);
        Assert.Equal(PrivacyRequestStatus.Completed, completed.Status);
    }

    [Fact]
    public void Privacy_routes_and_screen_are_Administrator_only()
    {
        Assert.False(DeskAccess.Allows("/api/privacy/subjects", "GET", [DeskAccess.Clerk]));
        Assert.False(DeskAccess.Allows("/api/privacy/requests", "POST", [DeskAccess.Clerk, DeskAccess.Reports, DeskAccess.Messages]));
        Assert.False(DeskAccess.AllowsPage("/privacy", [DeskAccess.Clerk]));
        Assert.True(DeskAccess.Allows("/api/privacy/subjects", "GET", [DeskAccess.Administrator]));
        Assert.True(DeskAccess.Allows("/api/privacy/subjects/client:1/erase", "POST", [DeskAccess.Administrator]));
        Assert.True(DeskAccess.AllowsPage("/privacy", [DeskAccess.Administrator]));
    }

    [Fact]
    public async Task Retention_settings_default_to_ten_years_and_saved_values_change_erasure_holds()
    {
        await StartAsync(new DateTime(2026, 6, 10, 10, 0, 0, DateTimeKind.Utc));
        Assert.False(DeskAccess.Allows("/api/privacy/retention-rules", "PUT", [DeskAccess.Clerk]));
        Assert.True(DeskAccess.Allows("/api/privacy/retention-rules", "PUT", [DeskAccess.Administrator]));

        var (clientId, _, invoiceId) = await SeedGuestWithStayInvoiceAndRegistrationAsync(
            firstName: "Nora", lastName: "Retention", email: "nora@example.test",
            phone: "+410000001", documentNumber: "CH456", street: null);

        var defaults = await _client.GetFromJsonAsync<PrivacyRetentionOverviewDto>("/api/privacy/retention-rules", Json);
        Assert.Equal(10, defaults!.InvoiceRetentionYears);
        Assert.Equal(10, defaults.AccountingRetentionYears);
        Assert.Equal(10, defaults.DunningRetentionYears);

        var saved = await _client.PutAsJsonAsync("/api/privacy/retention-rules", new PrivacySettingsDto
        {
            InvoiceRetentionYears = 12,
            AccountingRetentionYears = 11,
            DunningRetentionYears = 8,
            GuestRegistrationRetentionYears = 3
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var config = await _client.GetFromJsonAsync<SystemConfiguration>("/api/system/configuration", Json);
        Assert.Equal(12, config!.Privacy!.InvoiceRetentionYears);
        Assert.Equal(11, config.Privacy.AccountingRetentionYears);
        Assert.Equal(8, config.Privacy.DunningRetentionYears);
        Assert.Equal(3, config.Privacy.GuestRegistrationRetentionYears);
        Assert.Equal("EUR", config.DefaultCurrency);

        _clock.UtcNow = new DateTime(2037, 7, 1, 10, 0, 0, DateTimeKind.Utc);
        var preview = await _client.GetFromJsonAsync<PrivacyErasePreviewDto>($"/api/privacy/subjects/client:{clientId}/erase/preview", Json);
        var invoice = Assert.Single(preview!.Items, i => i.Collection == BillingService.DocumentCollection && i.RecordId == invoiceId);
        Assert.Equal(PrivacyEraseAction.Retain, invoice.Action);
        Assert.Contains(invoice.Holds, h => h.RetainUntil == new DateOnly(2038, 6, 10));

        var invalid = await _client.PutAsJsonAsync("/api/privacy/retention-rules", new PrivacySettingsDto { InvoiceRetentionYears = -1 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        config.Privacy.InvoiceRetentionYears = 101;
        var invalidConfig = await _client.PutAsJsonAsync("/api/system/configuration", config);
        Assert.Equal(HttpStatusCode.BadRequest, invalidConfig.StatusCode);

        var after = await _client.GetFromJsonAsync<PrivacyRetentionOverviewDto>("/api/privacy/retention-rules", Json);
        Assert.Equal(12, after!.InvoiceRetentionYears);

        config.Privacy.InvoiceRetentionYears = 10;
        var shortened = await _client.PutAsJsonAsync("/api/privacy/retention-rules", config.Privacy);
        Assert.Equal(HttpStatusCode.OK, shortened.StatusCode);
        var expired = await _client.GetFromJsonAsync<PrivacyErasePreviewDto>($"/api/privacy/subjects/client:{clientId}/erase/preview", Json);
        Assert.Equal(PrivacyEraseAction.Anonymize,
            Assert.Single(expired!.Items, i => i.Collection == BillingService.DocumentCollection && i.RecordId == invoiceId).Action);
    }

    private async Task StartAsync(DateTime startUtc, string? registrationStandard = null)
    {
        _root = Path.Combine(Path.GetTempPath(), "api-privacy-" + Guid.NewGuid().ToString("N"));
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
            DefaultYear = 2026,
            TimeZoneId = "UTC",
            RegistrationStandard = registrationStandard,
            Settings = new Dictionary<string, string>
            {
                ["TaxPricing"] = "Exclusive",
                ["TaxRateStay"] = "10",
                ["TaxRateProduct"] = "22"
            }
        });
        Assert.True(save.IsSuccessStatusCode, await save.Content.ReadAsStringAsync());
    }

    private async Task<(string ClientId, string BookingId, string InvoiceId)> SeedGuestWithStayInvoiceAndRegistrationAsync(
        string firstName, string lastName, string email, string phone, string documentNumber, string? street)
    {
        var room = await PostAsync<IdName>("/api/rooms", new { Name = "PR-" + Guid.NewGuid().ToString("N")[..6], Capacity = 2 });
        var tariff = await PostAsync<IdName>("/api/tariffs", new { Year = 2026, Name = "Rack " + room.Id, ApplicabilityMode = "AnyDay", PricePerNight = 100.0, IsActive = true });
        var assign = await _client.PostAsJsonAsync("/api/tariff-assignments", new { TariffId = tariff.Id, TargetType = "Room", TargetId = room.Id });
        Assert.True(assign.IsSuccessStatusCode);

        var client = await PostAsync<IdName>("/api/clients", new
        {
            FirstName = firstName,
            LastName = lastName,
            Email = email,
            Phone = phone,
            DocumentNumber = documentNumber,
            Street = street,
            Language = "en"
        });

        var booking = await PostAsync<IdName>("/api/bookings", new
        {
            Year = 2026,
            ClientId = client.Id,
            RoomId = room.Id,
            ArrivalDate = "2026-06-01",
            DepartureDate = "2026-06-05",
            Status = "CheckedOut",
            ExpectedGuestCount = 1,
            Notes = "VIP guest note"
        });

        var guestReg = await _client.PostAsJsonAsync("/api/booking-guests", new
        {
            Year = 2026,
            BookingId = booking.Id,
            ClientId = client.Id,
            GuestNumber = 1,
            CardState = "filed"
        });
        Assert.True(guestReg.IsSuccessStatusCode, await guestReg.Content.ReadAsStringAsync());

        var draft = await PostAsync<BillingDocumentDto>("/api/billing/documents/draft", new BillingDraftRequest(booking.Id, 2026));
        var issueResp = await _client.PostAsJsonAsync($"/api/billing/documents/{draft.Id}/issue", new BillingIssueRequest(draft.Id!, "Desk"));
        Assert.True(issueResp.IsSuccessStatusCode, await issueResp.Content.ReadAsStringAsync());
        var issued = (await issueResp.Content.ReadFromJsonAsync<BillingDocumentDto>(Json))!;

        return (client.Id, booking.Id, issued.Id!);
    }

    private async Task<T> PostAsync<T>(string url, object body)
    {
        var resp = await _client.PostAsJsonAsync(url, body);
        Assert.True(resp.IsSuccessStatusCode, $"{url} -> {resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}");
        return (await resp.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private sealed record IdName(string Id, string? Name = null);
}
