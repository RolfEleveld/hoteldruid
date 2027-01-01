using System.Collections.Concurrent;
using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services;

/// <summary>
/// Keeps consolidated ledger lines in memory after the first read.
/// Day folders and sequence files stay the source of truth: writes persist
/// first, then the matching day is updated in place.
/// </summary>
public sealed class CachingLedgerRepository : ILedgerRepository, ILedgerSnapshotReader, ILedgerMaintenance, ICacheReload, IDisposable
{
    private readonly ILedgerRepository _inner;
    private readonly string _dataRoot;
    private readonly ILogger<CachingLedgerRepository>? _logger;
    private readonly IListPayloadCache? _payloads;
    private readonly ConcurrentDictionary<DateTime, IReadOnlyList<LedgerEntry>> _days = new();
    private readonly SemaphoreSlim _warmLock = new(1, 1);
    private volatile bool _warmed;
    private bool _disposed;

    public CachingLedgerRepository(
        ILedgerRepository inner,
        string dataRoot,
        ILogger<CachingLedgerRepository>? logger = null,
        IListPayloadCache? payloads = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _dataRoot = dataRoot ?? throw new ArgumentNullException(nameof(dataRoot));
        _logger = logger;
        _payloads = payloads;
    }

    public static int LoadParallelism => Math.Clamp(Environment.ProcessorCount * 2, 4, 16);

    public bool IsWarm => _warmed;

    public Task WarmAsync() => EnsureWarmAsync();

    Task ICacheReload.ReloadAsync() => ReloadAsync();

    public async Task ReloadAsync()
    {
        await _warmLock.WaitAsync();
        try
        {
            _days.Clear();
            _warmed = false;
            await LoadAsync();
            _warmed = true;
        }
        finally
        {
            _warmLock.Release();
        }
    }

    public int CachedDayCount => _days.Count;

    public int CachedLineCount => _days.Values.Sum(day => day.Count);

    public Task<LedgerSnapshot?> GetSnapshotAsync(DateTime date)
        => _inner.GetSnapshotAsync(date);

    public async Task SaveSnapshotAsync(DateTime date, LedgerSnapshot snapshot)
    {
        await _inner.SaveSnapshotAsync(date, snapshot);
        await RefreshDayIfWarmAsync(date);
        InvalidatePayloads();
    }

    public async Task<LedgerEntry> AppendEntryAsync(DateTime date, LedgerEntry entry)
    {
        var saved = await _inner.AppendEntryAsync(date, entry);
        await RememberAppendIfWarmAsync(date, saved);
        InvalidatePayloads();
        return saved;
    }

    public Task<List<LedgerEntry>> GetEntriesSinceSequenceAsync(DateTime date, int fromSequence)
        => _inner.GetEntriesSinceSequenceAsync(date, fromSequence);

    public Task<List<LedgerEntry>> GetEntriesForDateAsync(DateTime date)
        => _inner.GetEntriesForDateAsync(date);

    public async Task<List<LedgerEntry>> GetEntriesForBookingAsync(string bookingId, DateTime from, DateTime to)
    {
        if (string.IsNullOrWhiteSpace(bookingId))
            throw new ArgumentException("Booking ID cannot be empty", nameof(bookingId));

        await EnsureWarmAsync();
        var start = from.Date;
        var end = to.Date;
        if (end < start)
            return new List<LedgerEntry>();

        var result = new List<LedgerEntry>();
        foreach (var date in DatesInRange(start, end))
        {
            foreach (var entry in _days[date])
            {
                if (entry.BookingId == bookingId)
                    result.Add(Clone(entry));
            }
        }

        return result;
    }

    public async Task<bool> AnyMatchingAsync(Func<LedgerEntry, bool> predicate)
    {
        if (predicate is null) throw new ArgumentNullException(nameof(predicate));

        await EnsureWarmAsync();
        foreach (var date in _days.Keys.OrderBy(day => day))
        {
            if (_days[date].Any(predicate))
                return true;
        }

        return false;
    }

    public Task<List<LedgerEntry>> GetEntriesByIdsAsync(IEnumerable<string> entryIds)
        => _inner.GetEntriesByIdsAsync(entryIds);

    public async Task<LedgerEntry?> RelabelEntryAsync(string currentId, string newId)
    {
        var saved = await _inner.RelabelEntryAsync(currentId, newId);
        if (saved is not null)
        {
            await RefreshDayIfWarmAsync(saved.Timestamp == default ? DateTime.UtcNow : saved.Timestamp);
            InvalidatePayloads();
        }

        return saved;
    }

    public async Task<List<LedgerEntry>> GetEntriesWithoutBookingAsync(DateTime from, DateTime to)
    {
        await EnsureWarmAsync();
        var result = new List<LedgerEntry>();
        foreach (var date in DatesInRange(from.Date, to.Date))
        {
            foreach (var entry in _days[date])
            {
                if (string.IsNullOrWhiteSpace(entry.BookingId))
                    result.Add(Clone(entry));
            }
        }

        return result;
    }

    public async Task<List<LedgerEntry>> GetConsolidatedAsync(DateTime date)
    {
        await EnsureWarmAsync();
        return _days.TryGetValue(date.Date, out var day)
            ? day.Select(Clone).ToList()
            : new List<LedgerEntry>();
    }

    public async Task<int> PurgeEntriesAsync(IReadOnlySet<string> entryIds)
    {
        if (_inner is not ILedgerMaintenance maintenance)
            return 0;
        var removed = await maintenance.PurgeEntriesAsync(entryIds);
        if (removed > 0)
        {
            await ReloadAsync();
            InvalidatePayloads();
        }
        return removed;
    }

    public async Task<List<LedgerEntry>> ReadAllAsync()
        => await GetEntriesInRangeAsync(DateTime.MinValue, DateTime.MaxValue);

    public async Task<List<LedgerEntry>> GetEntriesInRangeAsync(DateTime from, DateTime to)
    {
        await EnsureWarmAsync();
        var result = new List<LedgerEntry>();
        foreach (var date in DatesInRange(from.Date, to.Date))
            result.AddRange(_days[date].Select(Clone));
        return result;
    }

    public async Task<IReadOnlyList<LedgerEntry>> SnapshotRangeAsync(DateTime from, DateTime to)
    {
        await EnsureWarmAsync();
        var result = new List<LedgerEntry>();
        foreach (var date in DatesInRange(from.Date, to.Date))
            result.AddRange(_days[date]);
        return result;
    }

    public async Task<IReadOnlyList<LedgerEntry>> SnapshotBookingAsync(string bookingId, DateTime from, DateTime to)
    {
        if (string.IsNullOrWhiteSpace(bookingId))
            throw new ArgumentException("Booking ID cannot be empty", nameof(bookingId));

        await EnsureWarmAsync();
        var start = from.Date;
        var end = to.Date;
        if (end < start)
            return Array.Empty<LedgerEntry>();

        var result = new List<LedgerEntry>();
        foreach (var date in DatesInRange(start, end))
        {
            foreach (var entry in _days[date])
            {
                if (entry.BookingId == bookingId)
                    result.Add(entry);
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<LedgerEntry>> SnapshotUnassignedAsync(DateTime from, DateTime to)
    {
        await EnsureWarmAsync();
        var result = new List<LedgerEntry>();
        foreach (var date in DatesInRange(from.Date, to.Date))
        {
            foreach (var entry in _days[date])
            {
                if (string.IsNullOrWhiteSpace(entry.BookingId))
                    result.Add(entry);
            }
        }

        return result;
    }

    private void InvalidatePayloads()
        => _payloads?.InvalidateTag("ledger");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _warmLock.Dispose();
        if (_inner is IDisposable disposable)
            disposable.Dispose();
    }

    private async Task EnsureWarmAsync()
    {
        if (_warmed)
            return;

        await _warmLock.WaitAsync();
        try
        {
            if (_warmed)
                return;

            await LoadAsync();
            _warmed = true;
        }
        finally
        {
            _warmLock.Release();
        }
    }

    private async Task LoadAsync()
    {
        _days.Clear();
        var dates = EnumeratePartitionDates();
        if (dates.Count == 0)
            return;

        var options = new ParallelOptions { MaxDegreeOfParallelism = LoadParallelism };
        await Parallel.ForEachAsync(dates, options, async (date, _) =>
        {
            try
            {
                var day = await _inner.GetConsolidatedAsync(date);
                if (day.Count > 0)
                    _days[date] = day.Select(Clone).OrderBy(entry => entry.Sequence).ToList();
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Could not warm ledger lines for {Date}", date.ToString("yyyy-MM-dd"));
            }
        });

        _logger?.LogInformation("Warmed ledger cache with {Lines} lines across {Days} days", CachedLineCount, _days.Count);
    }

    private async Task RefreshDayIfWarmAsync(DateTime date)
    {
        await _warmLock.WaitAsync();
        try
        {
            if (!_warmed)
                return;

            var day = await _inner.GetConsolidatedAsync(date);
            StoreDay(date.Date, day);
        }
        finally
        {
            _warmLock.Release();
        }
    }

    private async Task RememberAppendIfWarmAsync(DateTime date, LedgerEntry saved)
    {
        await _warmLock.WaitAsync();
        try
        {
            if (!_warmed)
                return;

            var key = date.Date;
            var current = _days.TryGetValue(key, out var existing)
                ? existing.Select(Clone).ToList()
                : new List<LedgerEntry>();
            current.RemoveAll(entry => string.Equals(entry.Id, saved.Id, StringComparison.Ordinal));
            current.Add(Clone(saved));
            StoreDay(key, current);
        }
        finally
        {
            _warmLock.Release();
        }
    }

    private void StoreDay(DateTime date, IReadOnlyList<LedgerEntry> entries)
    {
        var stored = entries.Select(Clone).OrderBy(entry => entry.Sequence).ToList();
        if (stored.Count == 0)
            _days.TryRemove(date, out _);
        else
            _days[date] = stored;
    }

    private IEnumerable<DateTime> DatesInRange(DateTime start, DateTime end)
        => _days.Keys.Where(date => date >= start && date <= end).OrderBy(date => date);

    private List<DateTime> EnumeratePartitionDates()
    {
        var root = Path.Combine(_dataRoot, "ledger");
        if (!Directory.Exists(root))
            return new List<DateTime>();

        var dates = new List<DateTime>();
        foreach (var yearDir in Directory.EnumerateDirectories(root))
        {
            if (!int.TryParse(Path.GetFileName(yearDir), out var year))
                continue;

            foreach (var monthDir in Directory.EnumerateDirectories(yearDir))
            {
                if (!int.TryParse(Path.GetFileName(monthDir), out var month) || month is < 1 or > 12)
                    continue;

                foreach (var dayDir in Directory.EnumerateDirectories(monthDir))
                {
                    if (!int.TryParse(Path.GetFileName(dayDir), out var day) || day is < 1 or > 31)
                        continue;

                    try
                    {
                        dates.Add(new DateTime(year, month, day));
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                    }
                }
            }
        }

        dates.Sort();
        return dates;
    }

    internal static LedgerEntry Clone(LedgerEntry source)
    {
        return new LedgerEntry
        {
            Id = source.Id,
            Sequence = source.Sequence,
            Timestamp = source.Timestamp,
            EntryType = source.EntryType,
            BookingId = source.BookingId,
            JournalId = source.JournalId,
            AccountCode = source.AccountCode,
            AccountGroup = source.AccountGroup,
            Debit = source.Debit,
            Credit = source.Credit,
            CashRegisterId = source.CashRegisterId,
            PayerName = source.PayerName,
            SourceType = source.SourceType,
            SourceId = source.SourceId,
            Amount = source.Amount,
            Method = source.Method,
            Reference = source.Reference,
            Status = source.Status,
            CreatedBy = source.CreatedBy,
            AppliedTo = source.AppliedTo,
            Notes = source.Notes,
            PrintedInvoiceNumber = source.PrintedInvoiceNumber,
            ChargeKind = source.ChargeKind,
            IdempotencyKey = source.IdempotencyKey,
            DebtorId = source.DebtorId
        };
    }
}