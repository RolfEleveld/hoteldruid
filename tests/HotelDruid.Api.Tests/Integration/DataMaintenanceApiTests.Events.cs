using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace HotelDruid.Api.Tests.Integration;

public sealed partial class DataMaintenanceApiTests
{
    private static Dictionary<string, JsonElement> EventPayload(object value)
        => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(value))!;

    private static async Task SeedEventAsync(IKeyValueStore store, string id, DateTime occurred,
        string? entityType = null, string? entityId = null, object? payload = null, int deliveries = 2)
    {
        await store.PutAsync(IntegrationEventService.EventsCollection, id, new IntegrationEventStorage
        {
            EventType = IntegrationEventTypes.ExternalInbound,
            Source = "test",
            OccurredAtUtc = occurred,
            EntityType = entityType,
            EntityId = entityId,
            Payload = payload is null ? null : EventPayload(payload)
        }, indexKey: id);
        for (var i = 0; i < deliveries; i++)
            await SeedDeliveryAsync(store, id + "_d" + i, id, occurred);
    }

    private static Task SeedDeliveryAsync(IKeyValueStore store, string id, string eventId, DateTime created)
        => store.PutAsync(IntegrationEventService.DeliveriesCollection, id, new EventDeliveryStorage
        {
            EventId = eventId,
            EventType = IntegrationEventTypes.ExternalInbound,
            SubscriptionId = "sub_test",
            Status = EventDeliveryStatus.Failed,
            CreatedAtUtc = created
        }, indexKey: id);
    [Fact]
    public async Task IntegrationEvents_standalone_expiry_batches_resumes_and_reports_each_batch()
    {
        await StartAsync(new DateTime(2027, 1, 1, 8, 0, 0, DateTimeKind.Utc));
        var store = _factory.Services.GetRequiredService<IKeyValueStore>();
        var old = new DateTime(2016, 12, 31, 23, 59, 59, DateTimeKind.Utc);
        var cutoff = new DateTime(2017, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        for (var i = 0; i < 5; i++)
            await SeedEventAsync(store, "evt_old" + i, old, deliveries: 2);
        await SeedEventAsync(store, "evt_boundary", cutoff, deliveries: 1);
        await SeedEventAsync(store, "evt_recent", cutoff.AddYears(5), deliveries: 1);
        await SeedDeliveryAsync(store, "dlv_orphan_old", "evt_missing", old);
        await SeedDeliveryAsync(store, "dlv_orphan_recent", "evt_missing2", cutoff);

        var expected = new MaintenanceIntegrationEventsDto(ExpiredEvents: 5, ExpiredEventDeliveries: 11);
        var preview = await _client.GetFromJsonAsync<MaintenancePreviewDto>("/api/maintenance/preview", Json);
        Assert.Equal(expected, preview!.IntegrationEvents);

        var disabledPreview = await _client.GetFromJsonAsync<MaintenancePreviewDto>("/api/maintenance/preview?includeRetention=false", Json);
        Assert.Equal(new MaintenanceIntegrationEventsDto(), disabledPreview!.IntegrationEvents);

        var dry = await PostAsync<MaintenanceRunResultDto>("/api/maintenance/run", new MaintenanceRunRequest(DryRun: true, BatchSize: 2));
        Assert.Equal(expected, dry.IntegrationEvents);
        Assert.True(await store.ExistsAsync(IntegrationEventService.EventsCollection, "evt_old0"));

        var skipped = await PostAsync<MaintenanceRunResultDto>("/api/maintenance/run",
            new MaintenanceRunRequest(DryRun: false, IncludeRetention: false));
        Assert.Equal(new MaintenanceIntegrationEventsDto(), skipped.IntegrationEvents);
        Assert.True(await store.ExistsAsync(IntegrationEventService.EventsCollection, "evt_old0"));

        string? token = null;
        var removedEvents = 0;
        var removedDeliveries = 0;
        for (var batch = 1; batch <= 3; batch++)
        {
            var run = await PostAsync<MaintenanceRunResultDto>("/api/maintenance/run",
                new MaintenanceRunRequest(DryRun: false, BatchSize: 2, ResumeToken: token));
            Assert.False(run.IdempotentNoOp);
            Assert.Equal(batch == 3 ? 1 : 2, run.IntegrationEvents.ExpiredEvents);
            Assert.Equal(batch == 3 ? 3 : 4, run.IntegrationEvents.ExpiredEventDeliveries);
            Assert.Equal(Math.Max(0, 5 - batch * 2), run.IntegrationEvents.RemainingExpiredEvents);
            Assert.Equal(batch == 3, run.Completed);
            if (batch < 3)
            {
                Assert.False(string.IsNullOrWhiteSpace(run.ResumeToken));
                token = run.ResumeToken;
            }
            else Assert.Null(run.ResumeToken);

            removedEvents += run.IntegrationEvents.TotalEvents;
            removedDeliveries += run.IntegrationEvents.TotalDeliveries;
            var history = await _client.GetFromJsonAsync<List<MaintenanceRunHistoryItemDto>>("/api/maintenance/runs", Json);
            Assert.Equal(run.IntegrationEvents, Assert.Single(history!, h =>
                !h.DryRun && h.RunId == run.RunId && h.IntegrationEvents.RemainingExpiredEvents == run.IntegrationEvents.RemainingExpiredEvents).IntegrationEvents);
        }

        Assert.Equal(5, removedEvents);
        Assert.Equal(11, removedDeliveries);
        for (var i = 0; i < 5; i++)
        {
            Assert.False(await store.ExistsAsync(IntegrationEventService.EventsCollection, "evt_old" + i));
            Assert.False(await store.ExistsAsync(IntegrationEventService.DeliveriesCollection, $"evt_old{i}_d0"));
            Assert.False(await store.ExistsAsync(IntegrationEventService.DeliveriesCollection, $"evt_old{i}_d1"));
        }
        foreach (var id in new[] { "evt_boundary", "evt_recent" })
        {
            Assert.True(await store.ExistsAsync(IntegrationEventService.EventsCollection, id));
            Assert.True(await store.ExistsAsync(IntegrationEventService.DeliveriesCollection, id + "_d0"));
        }
        Assert.False(await store.ExistsAsync(IntegrationEventService.DeliveriesCollection, "dlv_orphan_old"));
        Assert.True(await store.ExistsAsync(IntegrationEventService.DeliveriesCollection, "dlv_orphan_recent"));

        var replay = await PostAsync<MaintenanceRunResultDto>("/api/maintenance/run",
            new MaintenanceRunRequest(DryRun: false, BatchSize: 2, ResumeToken: token));
        Assert.True(replay.IdempotentNoOp);
        Assert.Equal(0, replay.IntegrationEvents.TotalEvents);

        var again = await PostAsync<MaintenanceRunResultDto>("/api/maintenance/run", new MaintenanceRunRequest(DryRun: false));
        Assert.True(again.IdempotentNoOp);
        Assert.True(again.Completed);
        Assert.Equal(0, again.IntegrationEvents.TotalEvents);
        Assert.Equal(0, again.IntegrationEvents.TotalDeliveries);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(12)]
    public async Task IntegrationEvents_use_configured_privacy_retention(int years)
    {
        await StartAsync(new DateTime(2027, 1, 1, 8, 0, 0, DateTimeKind.Utc));
        var store = _factory.Services.GetRequiredService<IKeyValueStore>();
        var configStore = _factory.Services.GetRequiredService<ISystemConfigurationStore>();
        var config = (await configStore.GetAsync())!;
        config.Privacy!.AccountingRetentionYears = years;
        config.Privacy.InvoiceRetentionYears = years;
        await configStore.SaveAsync(config);

        var cutoff = new DateTime(2027 - years, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await SeedEventAsync(store, "evt_before", cutoff.AddSeconds(-1), deliveries: 1);
        await SeedEventAsync(store, "evt_at", cutoff, deliveries: 1);
        await SeedEventAsync(store, "evt_after", cutoff.AddDays(1), deliveries: 1);

        var preview = await _client.GetFromJsonAsync<MaintenancePreviewDto>("/api/maintenance/preview", Json);
        Assert.Equal(years, preview!.RetentionYears);
        Assert.Equal(1, preview.IntegrationEvents.ExpiredEvents);

        var run = await PostAsync<MaintenanceRunResultDto>("/api/maintenance/run", new MaintenanceRunRequest(DryRun: false));
        Assert.True(run.Completed);
        Assert.Equal(1, run.IntegrationEvents.ExpiredEvents);
        Assert.Equal(1, run.IntegrationEvents.ExpiredEventDeliveries);
        Assert.False(await store.ExistsAsync(IntegrationEventService.EventsCollection, "evt_before"));
        Assert.True(await store.ExistsAsync(IntegrationEventService.EventsCollection, "evt_at"));
        Assert.True(await store.ExistsAsync(IntegrationEventService.EventsCollection, "evt_after"));
    }
}
