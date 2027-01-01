using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using HotelDruid.Client.Pages;
using HotelDruid.Client.Services;
using HotelDruid.Shared;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelDruid.Client.Tests.Integration.Pages;

internal sealed class PrivacyPageMockHandler : HttpMessageHandler
{
    public int SearchCalls { get; private set; }
    public int DataMapCalls { get; private set; }
    public int RectifyCalls { get; private set; }
    public int PreviewEraseCalls { get; private set; }
    public int ExecuteEraseCalls { get; private set; }
    public int UpdateRequestCalls { get; private set; }
    public bool Req1Completed { get; private set; }
    public bool Erased { get; set; }
    public PrivacySettingsDto? SavedRetention { get; private set; }
    public static readonly string Marker = AnonymousGuest.Format(AnonymousGuest.Reference("c-1"));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = Uri.UnescapeDataString(request.RequestUri?.AbsolutePath ?? string.Empty);

        if (request.Method == HttpMethod.Put && path == "/api/privacy/retention-rules")
        {
            var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            SavedRetention = JsonSerializer.Deserialize<PrivacySettingsDto>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return JsonOk(new { });
        }
        var query = request.RequestUri?.Query ?? string.Empty;

        if (request.Method == HttpMethod.Get && path == "/api/privacy/subjects")
        {
            SearchCalls++;
            var matches = new[]
            {
                new PrivacySubjectMatchDto(
                    SubjectId: "client:c-1", SubjectKind: "Client", ClientId: "c-1",
                    DisplayName: Erased ? Marker : "Elena Rossi", Email: Erased ? null : "elena@example.test", Phone: "+41790000000",
                    DocumentNumber: "AA123", TaxCode: null, VatNumber: null,
                    MatchedIn: ["clients"], RelatedRecordCount: 3)
            };
            return JsonOk(matches);
        }

        if (request.Method == HttpMethod.Get && path == "/api/privacy/subjects/client:c-1/data-map")
        {
            DataMapCalls++;
            var map = new PrivacyDataMapDto(
                SubjectId: "client:c-1", SubjectKind: "Client", ClientId: "c-1", DisplayName: Erased ? Marker : "Elena Rossi",
                GeneratedUtc: new DateTime(2026, 6, 10, 10, 0, 0, DateTimeKind.Utc),
                Client: Erased ? new PrivacyClientFieldsDto(LastName: Marker) : new PrivacyClientFieldsDto(LastName: "Rossi", FirstName: "Elena", Emails: ["elena@example.test"]),
                Locations:
                [
                    new PrivacyDataLocationDto(PrivacyRecordCategory.ClientProfile, "clients", "c-1", "Client profile Elena Rossi", null, ["firstName", "lastName"], false, [], PrivacyEraseAction.Anonymize),
                    new PrivacyDataLocationDto(PrivacyRecordCategory.Invoice, "billing_documents", "inv-1", "Invoice 2026-00001", new DateOnly(2026, 6, 10), ["payer.name"], true,
                        [new PrivacyRetentionHold("core:invoice-retention", "core", "Issued invoices retained 10 years.", PrivacyEraseAction.Retain, new DateOnly(2036, 6, 10), 10)],
                        PrivacyEraseAction.Retain)
                ],
                CountsByCategory: new Dictionary<string, int> { ["client-profile"] = 1, ["invoice"] = 1 },
                LinkReplicationNotes: ["Desk Link replication is disabled."],
                PrivacyErased: Erased,
                AnonymousReference: Erased ? AnonymousGuest.Reference("c-1") : null);
            return JsonOk(map);
        }

        if (request.Method == HttpMethod.Post && path == "/api/privacy/subjects/client:c-1/rectify")
        {
            RectifyCalls++;
            return JsonOk(new PrivacyRectifyResultDto("client:c-1", "pr_rect1", ["LastName"], 0, new DateTime(2026, 6, 10, 10, 5, 0, DateTimeKind.Utc)));
        }

        if (request.Method == HttpMethod.Get && path == "/api/privacy/subjects/client:c-1/erase/preview")
        {
            PreviewEraseCalls++;
            return JsonOk(new PrivacyErasePreviewDto("client:c-1", "Elena Rossi", new DateOnly(2026, 6, 10), 0, 1, 1, 0,
                [
                    new PrivacyEraseItemDto(PrivacyRecordCategory.ClientProfile, "clients", "c-1", "Client profile Elena Rossi", PrivacyEraseAction.Anonymize, []),
                    new PrivacyEraseItemDto(PrivacyRecordCategory.Invoice, "billing_documents", "inv-1", "Invoice 2026-00001", PrivacyEraseAction.Retain,
                        [new PrivacyRetentionHold("core:invoice-retention", "core", "Retained 10 years", PrivacyEraseAction.Retain, new DateOnly(2036, 6, 10), 10)])
                ],
                ["Records marked 'retain' are protected by active retention holds."]));
        }

        if (request.Method == HttpMethod.Post && path == "/api/privacy/subjects/client:c-1/erase")
        {
            ExecuteEraseCalls++;
            return JsonOk(new PrivacyEraseResultDto("client:c-1", "pr_erase1", new DateTime(2026, 6, 10, 10, 10, 0, DateTimeKind.Utc), 0, 1, 1, 0, false, []));
        }

        if (request.Method == HttpMethod.Get && path == "/api/privacy/requests")
        {
            var all = new List<PrivacyRequestLogDto>
            {
                new PrivacyRequestLogDto("pr_overdue", "access", "client:c-1", "Elena Rossi",
                    new DateOnly(2026, 5, 1), new DateOnly(2026, 6, 1),
                    Req1Completed ? "completed" : "open",
                    IsOverdue: !Req1Completed, DaysUntilDue: -9, HandledBy: "admin",
                    CreatedUtc: new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc),
                    CompletedUtc: Req1Completed ? new DateTime(2026, 6, 10, 10, 0, 0, DateTimeKind.Utc) : null,
                    ActionSummary: null, Notes: "Email request"),
                new PrivacyRequestLogDto("pr_done", "export", "client:c-1", "Elena Rossi",
                    new DateOnly(2026, 6, 5), new DateOnly(2026, 7, 5),
                    "completed", IsOverdue: false, DaysUntilDue: 25, HandledBy: "admin",
                    CreatedUtc: new DateTime(2026, 6, 5, 8, 0, 0, DateTimeKind.Utc),
                    CompletedUtc: new DateTime(2026, 6, 5, 9, 0, 0, DateTimeKind.Utc),
                    ActionSummary: "Exported JSON", Notes: null)
            };

            if (query.Contains("status=overdue", StringComparison.OrdinalIgnoreCase))
                all = all.Where(r => r.IsOverdue).ToList();
            else if (query.Contains("status=completed", StringComparison.OrdinalIgnoreCase))
                all = all.Where(r => r.Status == "completed").ToList();

            return JsonOk(all);
        }

        if (request.Method == HttpMethod.Put && path == "/api/privacy/requests/pr_overdue")
        {
            UpdateRequestCalls++;
            Req1Completed = true;
            return JsonOk(new PrivacyRequestLogDto("pr_overdue", "access", "client:c-1", "Elena Rossi",
                new DateOnly(2026, 5, 1), new DateOnly(2026, 6, 1), "completed", false, -9, "admin",
                new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc), new DateTime(2026, 6, 10, 10, 0, 0, DateTimeKind.Utc), null, "Email request"));
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private static Task<HttpResponseMessage> JsonOk(object payload)
    {
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
    }
}

public class PrivacyPageTests : BunitContext
{
    private (IRenderedComponent<Privacy> Page, PrivacyPageMockHandler Handler) RenderPage()
    {
        var handler = new PrivacyPageMockHandler();
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        Services.AddScoped(_ => http);
        Services.AddScoped<PrivacyApiService>();
        Services.AddClientLocalizationTestSupport();
        JSInterop.Setup<bool>("hotelDruidFiles.download", _ => true).SetResult(true);
        return (Render<Privacy>(), handler);
    }

    [Fact]
    public void Search_inspect_export_rectify_erase_and_overdue_log_work_end_to_end()
    {
        var (cut, handler) = RenderPage();

        // Overdue request is highlighted on initial load
        cut.WaitForAssertion(() =>
        {
            var overdueRow = cut.Find("[data-testid='request-row-pr_overdue']");
            overdueRow.ClassList.Should().Contain("table-danger");
            cut.Find("[data-testid='overdue-badge-pr_overdue']").Should().NotBeNull();
        });

        // Search subject and inspect data map
        cut.Find("[data-testid='privacy-search-input']").Change("Elena");
        cut.Find("[data-testid='privacy-search-button']").Click();
        cut.WaitForAssertion(() => cut.Find("[data-testid='inspect-client:c-1']").Should().NotBeNull());

        cut.Find("[data-testid='inspect-client:c-1']").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find("[data-testid='privacy-data-map']").TextContent.Should().Contain("core:invoice-retention");
            cut.Find("[data-testid='privacy-data-map']").TextContent.Should().Contain("2036-06-10");
        });

        // Export JSON and CSV
        cut.Find("[data-testid='privacy-export-json']").Click();
        cut.Find("[data-testid='privacy-export-csv']").Click();
        JSInterop.VerifyInvoke("hotelDruidFiles.download", 2);

        // Rectify
        cut.Find("[data-testid='privacy-toggle-rectify']").Click();
        cut.Find("[data-testid='rectify-last-name']").Change("Rossi-Bianchi");
        cut.Find("[data-testid='privacy-rectify-save']").Click();
        cut.WaitForAssertion(() => handler.RectifyCalls.Should().Be(1));

        // Erase preview -> confirm checkbox -> execute
        cut.Find("[data-testid='privacy-preview-erase']").Click();
        cut.WaitForAssertion(() => cut.Find("[data-testid='privacy-erase-preview']").Should().NotBeNull());

        var executeBtn = cut.Find("[data-testid='privacy-erase-execute']");
        executeBtn.HasAttribute("disabled").Should().BeTrue();

        cut.Find("[data-testid='erase-confirm-checkbox']").Change(true);
        cut.Find("[data-testid='privacy-erase-execute']").Click();
        cut.WaitForAssertion(() => handler.ExecuteEraseCalls.Should().Be(1));

        // Complete overdue request
        cut.Find("[data-testid='complete-req-pr_overdue']").Click();
        cut.WaitForAssertion(() =>
        {
            handler.UpdateRequestCalls.Should().Be(1);
            cut.Find("[data-testid='request-row-pr_overdue']").ClassList.Should().NotContain("table-danger");
        });
    }
    [Fact]
    public void Retention_settings_show_ten_year_defaults_validate_and_save()
    {
        var (cut, handler) = RenderPage();
        cut.WaitForAssertion(() =>
        {
            cut.Find("[data-testid='retention-invoices']").GetAttribute("value").Should().Be("10");
            cut.Find("[data-testid='retention-accounting']").GetAttribute("value").Should().Be("10");
            cut.Find("[data-testid='retention-dunning']").GetAttribute("value").Should().Be("10");
        });

        cut.Find("[data-testid='retention-invoices']").Change("101");
        cut.Find("[data-testid='retention-save']").Click();
        cut.Find("[data-testid='retention-error']").Should().NotBeNull();
        handler.SavedRetention.Should().BeNull();

        cut.Find("[data-testid='retention-invoices']").Change("12");
        cut.Find("[data-testid='retention-registration']").Change("2");
        cut.Find("[data-testid='retention-save']").Click();
        cut.WaitForAssertion(() =>
        {
            handler.SavedRetention.Should().NotBeNull();
            handler.SavedRetention!.InvoiceRetentionYears.Should().Be(12);
            handler.SavedRetention.AccountingRetentionYears.Should().Be(10);
            handler.SavedRetention.GuestRegistrationRetentionYears.Should().Be(2);
            cut.Find("[data-testid='retention-saved']").Should().NotBeNull();
        });
    }

    [Theory]
    [InlineData("en", "Anonymous guest")]
    [InlineData("de", "Anonymer Gast")]
    [InlineData("es", "Huésped anónimo")]
    [InlineData("it", "Ospite anonimo")]
    public async Task Erased_client_is_shown_as_localized_anonymous_guest_and_cannot_be_rectified(string language, string label)
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(language);
            var marker = PrivacyPageMockHandler.Marker;
            var expected = $"{label} ({AnonymousGuest.Reference("c-1")})";

            var handler = new PrivacyPageMockHandler { Erased = true };
            using var http = new HttpClient(new AnonymousGuestDisplayHandler(handler)) { BaseAddress = new Uri("http://localhost/") };
            Services.AddScoped(_ => http);
            Services.AddScoped<PrivacyApiService>();
            Services.AddClientLocalizationTestSupport();

            var clients = await http.GetStringAsync("/api/privacy/subjects?q=test");
            clients.Should().Contain(expected);

            var exported = await http.GetAsync("/api/privacy/subjects/client:c-1/export?format=json");
            exported.StatusCode.Should().Be(HttpStatusCode.NotFound);

            var cut = Render<Privacy>();
            cut.Find("[data-testid='privacy-search-input']").Change(label);
            cut.Find("[data-testid='privacy-search-button']").Click();
            cut.WaitForAssertion(() => cut.Find("[data-testid='match-row-client:c-1']").TextContent.Should().Contain(expected));
            cut.Find("[data-testid='inspect-client:c-1']").Click();
            cut.WaitForAssertion(() =>
            {
                cut.Find("[data-testid='privacy-subject-name']").TextContent.Should().Contain(expected);
                cut.Find("[data-testid='privacy-anonymous']").Should().NotBeNull();
                cut.FindAll("[data-testid='privacy-toggle-rectify']").Should().BeEmpty();
            });
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

}
