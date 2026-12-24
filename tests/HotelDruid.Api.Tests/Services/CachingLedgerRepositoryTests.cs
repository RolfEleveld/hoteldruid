using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace HotelDruid.Api.Tests.Services;

public class CachingLedgerRepositoryTests : IAsyncLifetime
{
    private string _tempDataRoot = null!;
    private LedgerRepository _file = null!;
    private CountingLedgerRepository _counting = null!;
    private CachingLedgerRepository _cache = null!;
    private static readonly DateTime Day1 = new(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Day2 = new(2026, 5, 2, 0, 0, 0, DateTimeKind.Utc);

    public Task InitializeAsync()
    {
        _tempDataRoot = Path.Combine(Path.GetTempPath(), "ledger-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDataRoot);
        _file = new LedgerRepository(_tempDataRoot, new Mock<ILogger<LedgerRepository>>().Object);
        _counting = new CountingLedgerRepository(_file);
        _cache = new CachingLedgerRepository(_counting, _tempDataRoot);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _cache.Dispose();
        if (Directory.Exists(_tempDataRoot))
            Directory.Delete(_tempDataRoot, recursive: true);
        return Task.CompletedTask;
    }

    [Fact]
    public void Constructor_DoesNotWarmTheCache()
    {
        Assert.False(_cache.IsWarm);
        Assert.Equal(0, _cache.CachedDayCount);
        Assert.Equal(0, _counting.ConsolidatedReads);
        Assert.Equal(0, _counting.ReadAllCalls);
    }

    [Fact]
    public async Task FirstRead_WarmsCacheFromDisk()
    {
        await _file.AppendEntryAsync(Day1, Line("payment", "stay-1", 10));
        _counting.Reset();

        var lines = await _cache.GetConsolidatedAsync(Day1);

        Assert.True(_cache.IsWarm);
        Assert.Single(lines);
        Assert.Equal("stay-1", lines[0].BookingId);
        Assert.True(_counting.ConsolidatedReads >= 1);
    }

    [Fact]
    public async Task WarmReads_DoNotReloadDayFiles()
    {
        await _file.AppendEntryAsync(Day1, Line("payment", "stay-1", 10));
        await _file.AppendEntryAsync(Day2, Line("refund", "stay-2", 4));
        await _cache.ReadAllAsync();
        _counting.Reset();

        var range = await _cache.GetEntriesInRangeAsync(Day1, Day2);
        var booking = await _cache.GetEntriesForBookingAsync("stay-1", Day1, Day2);
        var hotel = await _cache.GetEntriesWithoutBookingAsync(Day1, Day2);
        var again = await _cache.GetConsolidatedAsync(Day1);

        Assert.Equal(2, range.Count);
        Assert.Single(booking);
        Assert.Empty(hotel);
        Assert.Single(again);
        Assert.Equal(0, _counting.ConsolidatedReads);
        Assert.Equal(0, _counting.ReadAllCalls);
    }

    [Fact]
    public async Task WarmUp_LoadsDaysInParallel()
    {
        for (var i = 0; i < 12; i++)
            await _file.AppendEntryAsync(Day1.AddDays(i), Line("payment", "stay-" + i, i + 1));

        _counting.Reset();
        _counting.ReadDelay = TimeSpan.FromMilliseconds(40);

        var lines = await _cache.ReadAllAsync();

        Assert.Equal(12, lines.Count);
        Assert.True(_counting.PeakConcurrentConsolidatedReads > 1, "Expected parallel ledger day reads during warm-up.");
        Assert.True(_counting.PeakConcurrentConsolidatedReads <= CachingLedgerRepository.LoadParallelism);
    }

    [Fact]
    public async Task AppendAndSnapshot_StayConsistentWithDiskFiles()
    {
        var first = await _cache.AppendEntryAsync(Day1, Line("payment", "stay-1", 15));
        Assert.Equal(15, (await _file.GetConsolidatedAsync(Day1)).Single().Amount);

        var warmed = await _cache.GetConsolidatedAsync(Day1);
        Assert.Equal(first.Id, warmed.Single().Id);

        var second = await _cache.AppendEntryAsync(Day1, Line("refund", "stay-1", 5));
        var afterAppend = await _cache.GetConsolidatedAsync(Day1);
        Assert.Equal(2, afterAppend.Count);
        Assert.Equal(second.Id, afterAppend[1].Id);
        Assert.Equal(2, (await _file.GetConsolidatedAsync(Day1)).Count);

        await _cache.SaveSnapshotAsync(Day1, new LedgerSnapshot
        {
            Date = Day1,
            Timestamp = Day1,
            SequenceAt = 2,
            Entries = afterAppend,
            TotalDayBalance = 0
        });

        var third = await _cache.AppendEntryAsync(Day1, Line("payment", "stay-1", 7));
        var consolidated = await _cache.GetConsolidatedAsync(Day1);
        var disk = await _file.GetConsolidatedAsync(Day1);
        Assert.Equal(3, consolidated.Count);
        Assert.Equal(disk.Select(line => line.Id), consolidated.Select(line => line.Id));
        Assert.Equal(third.Id, consolidated[2].Id);
        Assert.True(File.Exists(Path.Combine(_tempDataRoot, "ledger", "2026", "05", "01", "_snapshot.json")));
    }

    [Fact]
    public async Task RangeBookingAndUnassignedFilters_MatchDisk()
    {
        await _cache.AppendEntryAsync(Day1, Line("payment", "stay-1", 10));
        await _cache.AppendEntryAsync(Day1, Line("petty", null, 3));
        await _cache.AppendEntryAsync(Day2, Line("payment", "stay-2", 8));

        var range = await _cache.GetEntriesInRangeAsync(Day1, Day1);
        var booking = await _cache.GetEntriesForBookingAsync("stay-1", Day1, Day2);
        var hotel = await _cache.GetEntriesWithoutBookingAsync(Day1, Day2);

        Assert.Equal(2, range.Count);
        Assert.Single(booking);
        Assert.Equal("stay-1", booking[0].BookingId);
        Assert.Single(hotel);
        Assert.True(string.IsNullOrWhiteSpace(hotel[0].BookingId));
        Assert.Equal(range.Count, (await _file.GetEntriesInRangeAsync(Day1, Day1)).Count);
    }

    [Fact]
    public async Task ReturnedLine_IsAClone()
    {
        await _cache.AppendEntryAsync(Day1, Line("payment", "stay-1", 10));
        var first = (await _cache.GetConsolidatedAsync(Day1)).Single();
        first.Amount = 99;
        first.BookingId = "mutated";

        var second = (await _cache.GetConsolidatedAsync(Day1)).Single();
        Assert.Equal(10, second.Amount);
        Assert.Equal("stay-1", second.BookingId);
    }

    [Fact]
    public async Task SnapshotRange_ReturnsCachedLinesWithoutCloning()
    {
        await _cache.AppendEntryAsync(Day1, Line("payment", "stay-1", 10));
        var snapshot = await _cache.SnapshotRangeAsync(Day1, Day1);
        var clone = (await _cache.GetEntriesInRangeAsync(Day1, Day1)).Single();

        Assert.Same(snapshot.Single(), (await _cache.SnapshotRangeAsync(Day1, Day1)).Single());
        Assert.NotSame(snapshot.Single(), clone);
    }

    [Fact]
    public async Task ConcurrentReadsAndAppends_KeepCacheAlignedWithDisk()
    {
        await _cache.AppendEntryAsync(Day1, Line("seed", "stay-0", 1));
        await _cache.ReadAllAsync();

        var tasks = new List<Task>();
        for (var i = 0; i < 16; i++)
        {
            var n = i;
            tasks.Add(Task.Run(() => _cache.AppendEntryAsync(Day1, Line("live", "stay-" + n, n + 2))));
            tasks.Add(Task.Run(() => _cache.GetEntriesInRangeAsync(Day1, Day2)));
        }

        await Task.WhenAll(tasks);

        var cached = await _cache.GetConsolidatedAsync(Day1);
        var disk = await _file.GetConsolidatedAsync(Day1);
        Assert.Equal(disk.Count, cached.Count);
        Assert.Equal(disk.Select(line => line.Id).OrderBy(id => id), cached.Select(line => line.Id).OrderBy(id => id));
    }

    private static LedgerEntry Line(string type, string? bookingId, decimal amount)
        => new()
        {
            EntryType = type,
            BookingId = bookingId,
            Amount = amount,
            Debit = amount,
            Timestamp = Day1
        };

    private sealed class CountingLedgerRepository : ILedgerRepository
    {
        private readonly ILedgerRepository _inner;
        private int _consolidatedReads;
        private int _readAllCalls;
        private int _current;
        private int _peak;

        public CountingLedgerRepository(ILedgerRepository inner) => _inner = inner;

        public TimeSpan ReadDelay { get; set; }
        public int ConsolidatedReads => _consolidatedReads;
        public int ReadAllCalls => _readAllCalls;
        public int PeakConcurrentConsolidatedReads => _peak;

        public void Reset()
        {
            _consolidatedReads = 0;
            _readAllCalls = 0;
            _current = 0;
            _peak = 0;
        }

        public Task<LedgerSnapshot?> GetSnapshotAsync(DateTime date) => _inner.GetSnapshotAsync(date);
        public Task SaveSnapshotAsync(DateTime date, LedgerSnapshot snapshot) => _inner.SaveSnapshotAsync(date, snapshot);
        public Task<LedgerEntry> AppendEntryAsync(DateTime date, LedgerEntry entry) => _inner.AppendEntryAsync(date, entry);
        public Task<List<LedgerEntry>> GetEntriesSinceSequenceAsync(DateTime date, int fromSequence) => _inner.GetEntriesSinceSequenceAsync(date, fromSequence);
        public Task<List<LedgerEntry>> GetEntriesForDateAsync(DateTime date) => _inner.GetEntriesForDateAsync(date);
        public Task<List<LedgerEntry>> GetEntriesForBookingAsync(string bookingId, DateTime from, DateTime to) => _inner.GetEntriesForBookingAsync(bookingId, from, to);
        public Task<bool> AnyMatchingAsync(Func<LedgerEntry, bool> predicate) => _inner.AnyMatchingAsync(predicate);
        public Task<List<LedgerEntry>> GetEntriesByIdsAsync(IEnumerable<string> entryIds) => _inner.GetEntriesByIdsAsync(entryIds);
        public Task<LedgerEntry?> RelabelEntryAsync(string currentId, string newId) => _inner.RelabelEntryAsync(currentId, newId);
        public Task<List<LedgerEntry>> GetEntriesWithoutBookingAsync(DateTime from, DateTime to) => _inner.GetEntriesWithoutBookingAsync(from, to);

        public async Task<List<LedgerEntry>> GetConsolidatedAsync(DateTime date)
        {
            Interlocked.Increment(ref _consolidatedReads);
            var current = Interlocked.Increment(ref _current);
            UpdatePeak(current);
            try
            {
                if (ReadDelay > TimeSpan.Zero)
                    await Task.Delay(ReadDelay);
                return await _inner.GetConsolidatedAsync(date);
            }
            finally
            {
                Interlocked.Decrement(ref _current);
            }
        }

        public Task<List<LedgerEntry>> ReadAllAsync()
        {
            Interlocked.Increment(ref _readAllCalls);
            return _inner.ReadAllAsync();
        }

        public Task<List<LedgerEntry>> GetEntriesInRangeAsync(DateTime from, DateTime to)
            => _inner.GetEntriesInRangeAsync(from, to);

        private void UpdatePeak(int current)
        {
            while (true)
            {
                var peak = _peak;
                if (current <= peak)
                    return;
                if (Interlocked.CompareExchange(ref _peak, current, peak) == peak)
                    return;
            }
        }
    }
}
