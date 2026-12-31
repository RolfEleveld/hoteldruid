using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bunit;
using FluentAssertions;
using HotelDruid.Client.Pages;
using HotelDruid.Client.Services;
using HotelDruid.Shared;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelDruid.Client.Tests.Integration.Pages;

internal sealed class DunningPageMockHandler : HttpMessageHandler
{
    public int PreviewCalls { get; private set; }
    public int RunCalls { get; private set; }
    public int AdvanceCalls { get; private set; }
    public int PauseCalls { get; private set; }
    public int MarkSentCalls { get; private set; }
    public bool Item1Paused { get; private set; }
    public bool Doc1Sent { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri?.AbsolutePath ?? string.Empty;

        if (request.Method == HttpMethod.Get && path == "/api/billing/dunning/preview")
        {
            PreviewCalls++;
            var items = new[]
            {
                new BillingDunningPreviewItemDto(
                    InvoiceId: "inv-1", InvoiceNumber: "2026-00010", DebtorId: "deb-1",
                    PayerName: "Acme Corp", PayerKind: "Company",
                    DueDate: new DateOnly(2026, 5, 1), DaysOverdue: 15, OpenAmount: 300m,
                    CurrentLevel: 0, NextLevel: 1, NextLevelName: "Reminder",
                    FeeAmount: 0m, InterestAmount: 0m, Paused: Item1Paused, PauseReason: Item1Paused ? "Dispute" : null, Eligible: !Item1Paused),
                new BillingDunningPreviewItemDto(
                    InvoiceId: "inv-2", InvoiceNumber: "2026-00011", DebtorId: "deb-2",
                    PayerName: "Globex AG", PayerKind: "TravelAgency",
                    DueDate: new DateOnly(2026, 4, 10), DaysOverdue: 36, OpenAmount: 500m,
                    CurrentLevel: 2, NextLevel: 3, NextLevelName: "Final notice",
                    FeeAmount: 10m, InterestAmount: 0m, Paused: false, PauseReason: null, Eligible: true)
            };
            return JsonOk(items);
        }

        if (request.Method == HttpMethod.Get && path == "/api/billing/dunning/documents")
        {
            var docs = new[]
            {
                new BillingDunningDocumentDto(
                    Id: "dun-1", ReferenceNumber: "DUN-2026-00001", InvoiceId: "inv-2", InvoiceNumber: "2026-00011",
                    DebtorId: "deb-2", PayerId: "p-2", PayerName: "Globex AG", PayerKind: "TravelAgency",
                    BookingId: "b-2", Year: 2026, Level: 2, LevelName: "First notice",
                    IssueDate: new DateOnly(2026, 5, 1), DueDate: new DateOnly(2026, 4, 10),
                    DaysOverdue: 21, OpenAmount: 500m, FeeAmount: 0m, InterestAmount: 0m, TotalDue: 500m,
                    Currency: "EUR", Language: "en", CreatedUtc: new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc),
                    SentUtc: Doc1Sent ? new DateTime(2026, 5, 2, 10, 0, 0, DateTimeKind.Utc) : null,
                    SentBy: Doc1Sent ? "admin" : null,
                    SentChannel: Doc1Sent ? "manual" : null)
            };
            return JsonOk(docs);
        }

        if (request.Method == HttpMethod.Post && path == "/api/billing/dunning/run")
        {
            RunCalls++;
            return JsonOk(new BillingDunningRunResultDto(new DateOnly(2026, 5, 16), 2, 1, Item1Paused ? 1 : 0, []));
        }

        if (request.Method == HttpMethod.Post && path == "/api/billing/open-items/inv-1/dunning/advance")
        {
            AdvanceCalls++;
            return JsonOk(new BillingDunningDocumentDto(
                Id: "dun-2", ReferenceNumber: "DUN-2026-00002", InvoiceId: "inv-1", InvoiceNumber: "2026-00010",
                Level: 1, LevelName: "Reminder", TotalDue: 300m, Currency: "EUR"));
        }

        if (request.Method == HttpMethod.Put && path == "/api/billing/open-items/inv-1/dunning-pause")
        {
            PauseCalls++;
            Item1Paused = !Item1Paused;
            return JsonOk(new BillingOpenItemDto(InvoiceId: "inv-1", DunningPaused: Item1Paused));
        }

        if (request.Method == HttpMethod.Post && path == "/api/billing/dunning/documents/dun-1/sent")
        {
            MarkSentCalls++;
            Doc1Sent = true;
            return JsonOk(new BillingDunningDocumentDto(
                Id: "dun-1", ReferenceNumber: "DUN-2026-00001", InvoiceId: "inv-2", InvoiceNumber: "2026-00011",
                Level: 2, LevelName: "First notice", TotalDue: 500m, Currency: "EUR",
                SentUtc: new DateTime(2026, 5, 2, 10, 0, 0, DateTimeKind.Utc), SentBy: "admin", SentChannel: "manual"));
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private static Task<HttpResponseMessage> JsonOk<T>(T value) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
    });
}

public class DunningPageTests : BunitContext
{
    private readonly DunningPageMockHandler _handler = new();

    public DunningPageTests()
    {
        Services.AddClientLocalizationTestSupport();
        var client = new HttpClient(_handler) { BaseAddress = new Uri("http://localhost/") };
        Services.AddScoped(_ => client);
        Services.AddScoped<BookingFinanceApiService>();
    }

    [Fact]
    public void DunningPage_ListsOverdueByLevel_AndSupportsPreviewRunAdvancePauseAndMarkSent()
    {
        var cut = Render<Dunning>();

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Acme Corp");
            cut.Markup.Should().Contain("Globex AG");
            cut.Markup.Should().Contain("DUN-2026-00001");
        });

        // Filter to level 2 -> only Globex AG shown
        cut.Find("[data-testid='filter-level-2']").Click();
        cut.Markup.Should().Contain("Globex AG");
        cut.Markup.Should().NotContain("Acme Corp");

        // Back to all
        cut.Find("[data-testid='filter-all']").Click();
        cut.Markup.Should().Contain("Acme Corp");

        // Advance level on inv-1
        cut.Find("[data-testid='advance-inv-1']").Click();
        cut.WaitForAssertion(() => _handler.AdvanceCalls.Should().Be(1));

        // Pause inv-1 for dispute
        cut.Find("[data-testid='pause-inv-1']").Click();
        cut.WaitForAssertion(() =>
        {
            _handler.PauseCalls.Should().Be(1);
            cut.Markup.Should().Contain("Dispute");
        });

        // Run dunning
        cut.Find("[data-testid='dunning-run']").Click();
        cut.WaitForAssertion(() => _handler.RunCalls.Should().Be(1));

        // Record notice dun-1 as sent
        cut.Find("[data-testid='mark-sent-dun-1']").Click();
        cut.WaitForAssertion(() =>
        {
            _handler.MarkSentCalls.Should().Be(1);
            cut.FindAll("[data-testid='sent-badge-dun-1']").Should().HaveCount(1);
        });
    }
}
