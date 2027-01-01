using HotelDruid.Api.Models;
using HotelDruid.Api.Services;

namespace HotelDruid.Api.Services.Link;

/// <summary>
/// Queues ledger lines the desk posted. A line copied from the feed is appended once and not queued.
/// </summary>
public sealed class ReplicatingLedgerRepository : ILedgerRepository, ILedgerSnapshotReader, ILedgerMaintenance, ICacheReload
{
    private readonly ILedgerRepository _inner;
    private readonly LinkHub _link;

    public ReplicatingLedgerRepository(ILedgerRepository inner, LinkHub link)
    {
        _inner = inner;
        _link = link;
    }

    public Task<IReadOnlyList<LedgerEntry>> SnapshotRangeAsync(DateTime from, DateTime to)
        => _inner is ILedgerSnapshotReader snapshots
            ? snapshots.SnapshotRangeAsync(from, to)
            : FallbackRangeAsync(from, to);

    public Task<IReadOnlyList<LedgerEntry>> SnapshotBookingAsync(string bookingId, DateTime from, DateTime to)
        => _inner is ILedgerSnapshotReader snapshots
            ? snapshots.SnapshotBookingAsync(bookingId, from, to)
            : FallbackBookingAsync(bookingId, from, to);

    public Task<IReadOnlyList<LedgerEntry>> SnapshotUnassignedAsync(DateTime from, DateTime to)
        => _inner is ILedgerSnapshotReader snapshots
            ? snapshots.SnapshotUnassignedAsync(from, to)
            : FallbackUnassignedAsync(from, to);

    private async Task<IReadOnlyList<LedgerEntry>> FallbackRangeAsync(DateTime from, DateTime to)
        => await _inner.GetEntriesInRangeAsync(from, to);

    private async Task<IReadOnlyList<LedgerEntry>> FallbackBookingAsync(string bookingId, DateTime from, DateTime to)
        => await _inner.GetEntriesForBookingAsync(bookingId, from, to);

    private async Task<IReadOnlyList<LedgerEntry>> FallbackUnassignedAsync(DateTime from, DateTime to)
        => await _inner.GetEntriesWithoutBookingAsync(from, to);

    public Task<LedgerSnapshot?> GetSnapshotAsync(DateTime date) => _inner.GetSnapshotAsync(date);
    public Task SaveSnapshotAsync(DateTime date, LedgerSnapshot snapshot) => _inner.SaveSnapshotAsync(date, snapshot);
    public Task<List<LedgerEntry>> GetEntriesSinceSequenceAsync(DateTime date, int fromSequence) => _inner.GetEntriesSinceSequenceAsync(date, fromSequence);
    public Task<List<LedgerEntry>> GetEntriesForDateAsync(DateTime date) => _inner.GetEntriesForDateAsync(date);
    public Task<List<LedgerEntry>> GetEntriesForBookingAsync(string bookingId, DateTime from, DateTime to) => _inner.GetEntriesForBookingAsync(bookingId, from, to);
    public Task<bool> AnyMatchingAsync(Func<LedgerEntry, bool> predicate) => _inner.AnyMatchingAsync(predicate);
    public Task<List<LedgerEntry>> GetEntriesByIdsAsync(IEnumerable<string> entryIds) => _inner.GetEntriesByIdsAsync(entryIds);
    public Task<LedgerEntry?> RelabelEntryAsync(string currentId, string newId) => _inner.RelabelEntryAsync(currentId, newId);
    public Task<List<LedgerEntry>> GetEntriesWithoutBookingAsync(DateTime from, DateTime to) => _inner.GetEntriesWithoutBookingAsync(from, to);
    public Task<List<LedgerEntry>> GetConsolidatedAsync(DateTime date) => _inner.GetConsolidatedAsync(date);
    public Task<List<LedgerEntry>> ReadAllAsync() => _inner.ReadAllAsync();
    public Task<List<LedgerEntry>> GetEntriesInRangeAsync(DateTime from, DateTime to) => _inner.GetEntriesInRangeAsync(from, to);

    public async Task<LedgerEntry> AppendEntryAsync(DateTime date, LedgerEntry entry)
    {
        var saved = await _inner.AppendEntryAsync(date, entry);
        await _link.NoteLedgerAsync(date, saved);
        return saved;
    }

    public Task<int> PurgeEntriesAsync(IReadOnlySet<string> entryIds)
        => _inner is ILedgerMaintenance maintenance ? maintenance.PurgeEntriesAsync(entryIds) : Task.FromResult(0);

    public Task WarmAsync()
        => _inner is ICacheReload reload ? reload.WarmAsync() : Task.CompletedTask;

    public Task ReloadAsync()
        => _inner is ICacheReload reload ? reload.ReloadAsync() : Task.CompletedTask;
}
