namespace HotelDruid.Api.Services;

/// <summary>
/// Maintenance-only ledger partition cleanup used by retention purge runs.
/// Removes specified ledger entry IDs while preserving sequence numbers and O(1) lookup for surviving entries.
/// </summary>
public interface ILedgerMaintenance
{
    Task<int> PurgeEntriesAsync(IReadOnlySet<string> entryIds);
}
