using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services;

/// <summary>
/// Read-only ledger snapshots. Returned entries are the cached instances and must not be mutated.
/// </summary>
public interface ILedgerSnapshotReader
{
    Task<IReadOnlyList<LedgerEntry>> SnapshotRangeAsync(DateTime from, DateTime to);
    Task<IReadOnlyList<LedgerEntry>> SnapshotBookingAsync(string bookingId, DateTime from, DateTime to);
    Task<IReadOnlyList<LedgerEntry>> SnapshotUnassignedAsync(DateTime from, DateTime to);
}
