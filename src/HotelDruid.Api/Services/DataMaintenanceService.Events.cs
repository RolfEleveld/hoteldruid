using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

public sealed partial class DataMaintenanceService
{
    private sealed class IntegrationEventMaintenancePlan
    {
        public Dictionary<string, List<string>> EventsByChain { get; } = new(StringComparer.Ordinal);
        public List<string> ExpiredKeys { get; } = [];
        public Dictionary<string, List<string>> DeliveriesByEvent { get; } = new(StringComparer.Ordinal);
    }

    private async Task<IntegrationEventMaintenancePlan> BuildIntegrationEventPlanAsync(List<ChainPlan> chains, DateOnly cutoffDate)
    {
        var result = new IntegrationEventMaintenancePlan();
        var events = await IntegrationEventReferences.ReadAsync<IntegrationEventStorage>(_store, IntegrationEventService.EventsCollection);
        var deliveries = await IntegrationEventReferences.ReadAsync<EventDeliveryStorage>(_store, IntegrationEventService.DeliveriesCollection);
        foreach (var (id, delivery) in deliveries)
        {
            if (!result.DeliveriesByEvent.TryGetValue(delivery.EventId, out var list))
                result.DeliveriesByEvent[delivery.EventId] = list = [];
            list.Add(id);
        }

        var chainByReference = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chain in chains)
        {
            foreach (var id in chain.BookingIds)
                if (!string.IsNullOrWhiteSpace(id)) chainByReference.TryAdd(id, chain.Key);
            foreach (var record in chain.RecordsToDelete)
                if (!string.IsNullOrWhiteSpace(record.Id)) chainByReference.TryAdd(record.Id, chain.Key);
            foreach (var line in chain.LedgerEntries)
            {
                if (!string.IsNullOrWhiteSpace(line.JournalId)) chainByReference.TryAdd(line.JournalId!, chain.Key);
                if (!string.IsNullOrWhiteSpace(line.Id)) chainByReference.TryAdd(line.Id!, chain.Key);
            }
        }

        var cutoff = cutoffDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        foreach (var (id, ev) in events.OrderBy(kv => kv.Value.OccurredAtUtc).ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            string? chainKey = null;
            if (chainByReference.Count > 0)
            {
                foreach (var reference in IntegrationEventReferences.Extract(ev))
                {
                    if (reference.Kind == EventReferenceKind.Guest) continue;
                    if (chainByReference.TryGetValue(reference.Value, out var found))
                    {
                        chainKey = found;
                        break;
                    }
                }
            }

            if (chainKey is not null)
            {
                if (!result.EventsByChain.TryGetValue(chainKey, out var list))
                    result.EventsByChain[chainKey] = list = [];
                list.Add(id);
            }
            else if (IntegrationEventReferences.Utc(ev.OccurredAtUtc) < cutoff)
            {
                result.ExpiredKeys.Add("event:" + id);
            }
        }

        foreach (var (id, delivery) in deliveries.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!events.ContainsKey(delivery.EventId) && IntegrationEventReferences.Utc(delivery.CreatedAtUtc) < cutoff)
                result.ExpiredKeys.Add("delivery:" + id);
        }

        return result;
    }

    private static MaintenanceIntegrationEventsDto PreviewIntegrationEvents(IntegrationEventMaintenancePlan? plan)
    {
        if (plan is null) return new MaintenanceIntegrationEventsDto();
        int DeliveryCount(string eventId) => plan.DeliveriesByEvent.TryGetValue(eventId, out var list) ? list.Count : 0;
        var chainEvents = plan.EventsByChain.Values.SelectMany(v => v).ToList();
        return new MaintenanceIntegrationEventsDto(
            ChainEvents: chainEvents.Count,
            ChainEventDeliveries: chainEvents.Sum(DeliveryCount),
            ExpiredEvents: plan.ExpiredKeys.Count(k => k.StartsWith("event:", StringComparison.Ordinal)),
            ExpiredEventDeliveries: plan.ExpiredKeys.Sum(k => k.StartsWith("event:", StringComparison.Ordinal) ? DeliveryCount(k[6..]) : 1));
    }

    private async Task<bool> IsIntegrationEventExpiredAsync(string eventId, DateOnly cutoffDate)
    {
        var ev = await _store.GetAsync<IntegrationEventStorage>(IntegrationEventService.EventsCollection, eventId);
        return ev is not null && DateOnly.FromDateTime(IntegrationEventReferences.Utc(ev.OccurredAtUtc)) < cutoffDate;
    }

    private async Task<bool> DeleteIfExistsAsync(string collection, string id)
    {
        if (!await _store.ExistsAsync(collection, id)) return false;
        try
        {
            await _store.DeleteAsync(collection, id);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    // Deliveries are removed first so an interrupted run never leaves retryable deliveries without their event.
    private async Task<(int Events, int Deliveries)> DeleteIntegrationEventAsync(string eventId, IntegrationEventMaintenancePlan plan)
    {
        var deliveries = 0;
        if (plan.DeliveriesByEvent.TryGetValue(eventId, out var list))
        {
            foreach (var deliveryId in list)
                if (await DeleteIfExistsAsync(IntegrationEventService.DeliveriesCollection, deliveryId)) deliveries++;
        }
        var removed = await DeleteIfExistsAsync(IntegrationEventService.EventsCollection, eventId);
        return (removed ? 1 : 0, deliveries);
    }
}
