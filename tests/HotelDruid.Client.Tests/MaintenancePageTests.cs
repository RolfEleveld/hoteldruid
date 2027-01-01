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

internal sealed class MaintenancePageMockHandler : HttpMessageHandler
{
    public int PreviewCalls { get; private set; }
    public int RunCalls { get; private set; }
    public int RepairIndexCalls { get; private set; }
    public bool FirstBatchDone { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = Uri.UnescapeDataString(request.RequestUri?.AbsolutePath ?? string.Empty);

        if (request.Method == HttpMethod.Get && path == "/api/maintenance/preview")
        {
            PreviewCalls++;
            var preview = new MaintenancePreviewDto(
                AsOfDate: new DateOnly(2027, 1, 1),
                RetentionYears: 10,
                CutoffDate: new DateOnly(2017, 1, 1),
                TotalChainsEvaluated: 15,
                ExpiredBookingChains: FirstBatchDone ? 2 : 5,
                ExpiredCancelledBookingChains: 1,
                ExpiredPosSaleChains: 2,
                TotalExpiredChains: FirstBatchDone ? 5 : 8,
                TotalExpiredRecords: 24,
                TotalExpiredLedgerEntries: 40,
                PurgedFiscalYears: [2016],
                CarryForwardLinesPlanned: 4,
                GuestsToRemoveCount: 3,
                GuestsKeptCount: 4,
                BlockedCount: 1,
                BlockedItems:
                [
                    new MaintenanceBlockedItemDto("booking", "b-open", "Booking b-open (2016-05-01..2016-05-03)", "unpaid-open-item", 120.00m, new DateOnly(2016, 5, 3))
                ],
                SampleExpiredChains: [],
                SampleGuestsToRemove: [],
                IndexAndCacheReport: new MaintenanceIndexCacheReportDto(12, 1, 0, 0, 0, 0, false, []));
            return JsonOk(preview);
        }

        if (request.Method == HttpMethod.Get && path == "/api/maintenance/checkpoints")
        {
            var list = FirstBatchDone
                ? new List<MaintenanceCheckpointDto>
                {
                    new("chk_1", "maint_1", new DateOnly(2027, 1, 1), 10, new DateOnly(2017, 1, 1), 8, 3, 5, false, DateTime.UtcNow, DateTime.UtcNow)
                }
                : [];
            return JsonOk(list);
        }

        if (request.Method == HttpMethod.Get && path == "/api/maintenance/runs")
        {
            var runs = new List<MaintenanceRunHistoryItemDto>
            {
                new("maint_prev", false, "cli", "cron", new DateTime(2026, 12, 31, 3, 0, 0, DateTimeKind.Utc),
                    new DateTime(2026, 12, 31, 3, 0, 2, DateTimeKind.Utc), 2000, new DateOnly(2026, 12, 31), 10, new DateOnly(2016, 12, 31),
                    4, 0, true, null, 3, 0, 1, 12, 20, 4, 2, 1, 1, 1)
            };
            return JsonOk(runs);
        }

        if (request.Method == HttpMethod.Post && path == "/api/maintenance/run")
        {
            RunCalls++;
            FirstBatchDone = true;
            var result = new MaintenanceRunResultDto(
                "maint_1", false, "ui", "admin", DateTime.UtcNow, DateTime.UtcNow, 150,
                new DateOnly(2027, 1, 1), 10, new DateOnly(2017, 1, 1), 3, 3, 3, 5, false, "chk_1",
                3, 0, 0, 9, 12, 4, [2016], 0, 4, 1, [],
                new MaintenanceIndexCacheReportDto(12, 0, 0, 0, 0, 0, true, []), false);
            return JsonOk(result);
        }

        if (request.Method == HttpMethod.Post && path == "/api/maintenance/indexes/validate")
        {
            RepairIndexCalls++;
            return JsonOk(new MaintenanceIndexCacheReportDto(12, 1, 0, 0, 0, 1, true, []));
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private static Task<HttpResponseMessage> JsonOk<T>(T value)
        => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
        });
}

public sealed class MaintenancePageTests : BunitContext
{
    private readonly MaintenancePageMockHandler _handler = new();

    public MaintenancePageTests()
    {
        Services.AddLocalization();
        var http = new HttpClient(_handler) { BaseAddress = new Uri("http://localhost/") };
        Services.AddSingleton(http);
        Services.AddSingleton(new MaintenanceApiService(http));
    }

    [Fact]
    public void Maintenance_page_renders_preview_blocked_items_history_and_runs_batch()
    {
        var cut = Render<Maintenance>();

        cut.Markup.Should().Contain("Data maintenance");
        cut.Markup.Should().Contain("unpaid-open-item");
        cut.Markup.Should().Contain("120.00");
        cut.Markup.Should().Contain("cron");
        _handler.PreviewCalls.Should().BeGreaterThanOrEqualTo(1);

        var runBtn = cut.Find("button.btn-primary");
        runBtn.Click();

        _handler.RunCalls.Should().Be(1);
        cut.Markup.Should().Contain("Batched maintenance in progress");
        cut.Markup.Should().Contain("Resume next batch");

        var repairBtn = cut.Find("button.btn-outline-primary");
        repairBtn.Click();
        _handler.RepairIndexCalls.Should().Be(1);
    }
}
