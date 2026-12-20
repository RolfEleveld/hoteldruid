using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services.Link;

/// <summary>
/// Queues ledger lines the desk posted. A line copied from the feed is appended once and not queued.
/// </summary>
public sealed class ReplicatingLedgerRepository : ILedgerRepository
{
    private readonly ILedgerRepository _inner;
    private readonly LinkHub _link;

    public ReplicatingLedgerRepository(ILedgerRepository inner, LinkHub link)
    {
        _inner = inner;
        _link = link;
    }

    public Task<LedgerSnapshot?> GetSnapshotAsync(DateTime date) => _inner.GetSnapshotAsync(date);
    public Task SaveSnapshotAsync(DateTime date, LedgerSnapshot snapshot) => _inner.SaveSnapshotAsync(date, snapshot);
    public Task<List<LedgerEntry>> GetEntriesSinceSequenceAsync(DateTime date, int fromSequence) => _inner.GetEntriesSinceSequenceAsync(date, fromSequence);
    public Task<List<LedgerEntry>> GetEntriesForDateAsync(DateTime date) => _inner.GetEntriesForDateAsync(date);
    public Task<List<LedgerEntry>> GetEntriesForBookingAsync(string bookingId, DateTime from, DateTime to) => _inner.GetEntriesForBookingAsync(bookingId, from, to);
    public Task<bool> AnyMatchingAsync(Func<LedgerEntry, bool> predicate) => _inner.AnyMatchingAsync(predicate);
    public Task<List<LedgerEntry>> GetEntriesByIdsAsync(IEnumerable<string> entryIds) => _inner.GetEntriesByIdsAsync(entryIds);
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
}
