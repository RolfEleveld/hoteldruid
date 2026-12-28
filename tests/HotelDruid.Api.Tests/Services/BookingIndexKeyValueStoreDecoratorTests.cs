using System.Collections.Concurrent;
using HotelDruid.Api.Models;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace HotelDruid.Api.Services.Tests;

public class BookingIndexKeyValueStoreDecoratorTests : IAsyncLifetime
{
    private string _tempDataRoot = null!;
    private FileKeyValueStore _fileStore = null!;
    private TrackingKeyValueStore _tracking = null!;
    private ClientIndexKeyValueStoreDecorator _store = null!;

    public async Task InitializeAsync()
    {
        _tempDataRoot = Path.Combine(Path.GetTempPath(), "booking-index-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDataRoot);
        _fileStore = new FileKeyValueStore(_tempDataRoot, new Mock<ILogger<FileKeyValueStore>>().Object);
        _tracking = new TrackingKeyValueStore(_fileStore);
        _store = new ClientIndexKeyValueStoreDecorator(_tracking, _tempDataRoot);
        await Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _store.Dispose();
        _fileStore.Dispose();
        if (Directory.Exists(_tempDataRoot))
            Directory.Delete(_tempDataRoot, recursive: true);
        await Task.CompletedTask;
    }

    [Fact]
    public void Constructor_DoesNotWarmStayCollections()
    {
        Assert.False(_store.IsWarmFor("bookings"));
        Assert.False(_store.IsWarmFor("cancelled_bookings"));
        Assert.False(_store.IsWarmFor("expenses"));
        Assert.False(_store.IsWarmFor("stay_groups"));
        Assert.Equal(0, _tracking.GetCount("bookings"));
    }

    [Fact]
    public async Task FirstBookingRead_WarmsOnlyBookings()
    {
        var id = await SeedBookingAsync("stay-1");
        _tracking.Reset();

        var booking = await _store.GetAsync<BookingStorageModel>("bookings", id);

        Assert.True(_store.IsWarmFor("bookings"));
        Assert.False(_store.IsWarmFor("cancelled_bookings"));
        Assert.False(_store.IsWarm);
        Assert.Equal("stay-1", booking?.ClientId);
        Assert.True(_tracking.GetCount("bookings") >= 1);
    }

    [Fact]
    public async Task WarmReads_DoNotReloadStayFiles()
    {
        var bookingId = await SeedBookingAsync("stay-1");
        var cancelledId = await SeedCancelledAsync("stay-old");
        var expenseId = await SeedExpenseAsync("Coffee");
        await _store.GetAsync<BookingStorageModel>("bookings", bookingId);
        await _store.GetAsync<CancelledBookingStorageModel>("cancelled_bookings", cancelledId);
        await _store.GetAsync<ExpenseStorageModel>("expenses", expenseId);
        _tracking.Reset();

        Assert.Single(await _store.ListAsync<BookingStorageModel>("bookings"));
        Assert.Single(await _store.ListAsync<CancelledBookingStorageModel>("cancelled_bookings"));
        Assert.Single(await _store.ListAsync<ExpenseStorageModel>("expenses"));
        Assert.Equal("stay-1", (await _store.GetAsync<BookingStorageModel>("bookings", bookingId))?.ClientId);
        Assert.Equal(0, _tracking.GetCount("bookings"));
        Assert.Equal(0, _tracking.GetCount("cancelled_bookings"));
        Assert.Equal(0, _tracking.GetCount("expenses"));
        Assert.Equal(0, _tracking.ListCount("bookings"));
    }

    [Fact]
    public async Task WarmUp_LoadsBookingsInParallel()
    {
        const int count = 24;
        for (var i = 0; i < count; i++)
            await SeedBookingAsync("stay-" + i);

        _tracking.Reset();
        _tracking.GetDelay = TimeSpan.FromMilliseconds(40);

        var listed = await _store.ListAsync<BookingStorageModel>("bookings");

        Assert.Equal(count, listed.Count);
        Assert.True(_tracking.PeakConcurrentGets("bookings") > 1, "Expected parallel booking file reads during warm-up.");
        Assert.True(_tracking.PeakConcurrentGets("bookings") <= ClientIndexKeyValueStoreDecorator.LoadParallelism);
    }

    [Fact]
    public async Task BookingCreateUpdateDelete_StayConsistentWithDiskFiles()
    {
        var id = await _store.CreateAsync("bookings", "2026_stay1", new BookingStorageModel
        {
            Year = 2026,
            ClientId = "guest-1",
            Status = "Confirmed",
            Notes = "Late arrival"
        });

        Assert.Equal("Late arrival", (await _fileStore.GetAsync<BookingStorageModel>("bookings", id))?.Notes);
        Assert.Equal("Confirmed", (await _store.GetAsync<BookingStorageModel>("bookings", id))?.Status);

        await _store.UpdateAsync("bookings", id, new BookingStorageModel
        {
            Year = 2026,
            ClientId = "guest-1",
            Status = "CheckedIn",
            Notes = "Arrived"
        });

        Assert.Equal("CheckedIn", (await _fileStore.GetAsync<BookingStorageModel>("bookings", id))?.Status);
        Assert.Equal("Arrived", (await _store.GetAsync<BookingStorageModel>("bookings", id))?.Notes);

        await _store.DeleteAsync("bookings", id);

        Assert.False(await _fileStore.ExistsAsync("bookings", id));
        Assert.False(await _store.ExistsAsync("bookings", id));
        Assert.Null(await _store.GetAsync<BookingStorageModel>("bookings", id));
    }

    [Fact]
    public async Task CancelledAndExpenseWrites_StayConsistentWithDiskFiles()
    {
        var cancelledId = await _store.CreateAsync("cancelled_bookings", "2026_cancel1", new CancelledBookingStorageModel
        {
            Year = 2026,
            ClientId = "guest-2",
            BookingId = "stay-2",
            Status = "Cancelled"
        });
        var expenseId = await _store.CreateAsync("expenses", "2026_exp1", new ExpenseStorageModel
        {
            Year = 2026,
            Description = "Soap",
            Amount = 4
        });

        Assert.Equal("stay-2", (await _store.GetAsync<CancelledBookingStorageModel>("cancelled_bookings", cancelledId))?.BookingId);
        Assert.Equal("Soap", (await _fileStore.GetAsync<ExpenseStorageModel>("expenses", expenseId))?.Description);

        await _store.PutAsync("cancelled_bookings", cancelledId, new CancelledBookingStorageModel
        {
            Year = 2026,
            ClientId = "guest-2",
            BookingId = "stay-2",
            Status = "Cancelled",
            Notes = "Guest asked"
        }, "2026_cancel1");
        await _store.UpdateAsync("expenses", expenseId, new ExpenseStorageModel
        {
            Year = 2026,
            Description = "Soap and towels",
            Amount = 7
        });

        Assert.Equal("Guest asked", (await _store.GetAsync<CancelledBookingStorageModel>("cancelled_bookings", cancelledId))?.Notes);
        Assert.Equal(7, (await _fileStore.GetAsync<ExpenseStorageModel>("expenses", expenseId))?.Amount);

        await _store.DeleteAsync("cancelled_bookings", cancelledId);
        await _store.DeleteAsync("expenses", expenseId);

        Assert.False(await _store.ExistsAsync("cancelled_bookings", cancelledId));
        Assert.False(await _fileStore.ExistsAsync("expenses", expenseId));
    }

    [Fact]
    public async Task ReturnedBookingAndExpense_AreClones()
    {
        var bookingId = await SeedBookingAsync("stay-clone");
        var expenseId = await SeedExpenseAsync("Clone");

        var booking = await _store.GetAsync<BookingStorageModel>("bookings", bookingId);
        Assert.NotNull(booking);
        booking!.Notes = "Mutated";
        booking.DeletedAt = DateTime.UtcNow;

        var expense = await _store.GetAsync<ExpenseStorageModel>("expenses", expenseId);
        Assert.NotNull(expense);
        expense!.Description = "Mutated";
        expense.DeletedAt = DateTime.UtcNow;

        var bookingAgain = await _store.GetAsync<BookingStorageModel>("bookings", bookingId);
        var expenseAgain = await _store.GetAsync<ExpenseStorageModel>("expenses", expenseId);
        Assert.Null(bookingAgain?.Notes);
        Assert.Null(bookingAgain?.DeletedAt);
        Assert.Equal("Clone", expenseAgain?.Description);
        Assert.Null(expenseAgain?.DeletedAt);
    }

    [Fact]
    public async Task ConcurrentBookingReadsAndWrites_KeepIndexAlignedWithDisk()
    {
        var ids = new ConcurrentBag<string>();
        for (var i = 0; i < 8; i++)
            ids.Add(await SeedBookingAsync("seed-" + i));

        await _store.ListAsync<BookingStorageModel>("bookings");

        var errors = new ConcurrentBag<Exception>();
        var tasks = new List<Task>();
        for (var i = 0; i < 16; i++)
        {
            var n = i;
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    ids.Add(await _store.CreateAsync("bookings", "2026_live" + n, new BookingStorageModel
                    {
                        Year = 2026,
                        ClientId = "live-" + n,
                        Status = "Confirmed"
                    }));
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            }));
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    _ = await _store.ListAsync<BookingStorageModel>("bookings");
                    _ = await _store.ListIndexedAsync<BookingStorageModel>("bookings");
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            }));
        }

        await Task.WhenAll(tasks);
        Assert.Empty(errors);

        var snapshot = ids.ToArray();
        await _store.UpdateAsync("bookings", snapshot[0], new BookingStorageModel { Year = 2026, ClientId = "seed-0", Notes = "Updated" });
        await _store.DeleteAsync("bookings", snapshot[1]);

        var listed = await _store.ListAsync<BookingStorageModel>("bookings");
        var disk = await _fileStore.ListAsync<BookingStorageModel>("bookings");
        Assert.Equal(disk.Count, listed.Count);
        Assert.Equal("Updated", (await _store.GetAsync<BookingStorageModel>("bookings", snapshot[0]))?.Notes);
        Assert.False(await _store.ExistsAsync("bookings", snapshot[1]));
        Assert.False(await _fileStore.ExistsAsync("bookings", snapshot[1]));
    }

    private Task<string> SeedBookingAsync(string clientId)
        => _fileStore.CreateAsync("bookings", "2026_" + Guid.NewGuid().ToString("N"), new BookingStorageModel
        {
            Year = 2026,
            ClientId = clientId,
            Status = "Confirmed"
        });

    private Task<string> SeedCancelledAsync(string bookingId)
        => _fileStore.CreateAsync("cancelled_bookings", "2026_" + Guid.NewGuid().ToString("N"), new CancelledBookingStorageModel
        {
            Year = 2026,
            BookingId = bookingId,
            Status = "Cancelled"
        });

    private Task<string> SeedExpenseAsync(string description)
        => _fileStore.CreateAsync("expenses", "2026_" + Guid.NewGuid().ToString("N"), new ExpenseStorageModel
        {
            Year = 2026,
            Description = description,
            Amount = 3
        });

    private sealed class TrackingKeyValueStore : IKeyValueStore
    {
        private readonly IKeyValueStore _inner;
        private readonly ConcurrentDictionary<string, int> _gets = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, int> _lists = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, int> _current = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, int> _peak = new(StringComparer.Ordinal);

        public TrackingKeyValueStore(IKeyValueStore inner) => _inner = inner;

        public TimeSpan GetDelay { get; set; }
        public int GetCount(string collection) => _gets.TryGetValue(collection, out var count) ? count : 0;
        public int ListCount(string collection) => _lists.TryGetValue(collection, out var count) ? count : 0;
        public int PeakConcurrentGets(string collection) => _peak.TryGetValue(collection, out var peak) ? peak : 0;

        public void Reset()
        {
            _gets.Clear();
            _lists.Clear();
            _current.Clear();
            _peak.Clear();
        }

        public async Task<T?> GetAsync<T>(string collectionName, string id) where T : class
        {
            _gets.AddOrUpdate(collectionName, 1, (_, count) => count + 1);
            var current = _current.AddOrUpdate(collectionName, 1, (_, count) => count + 1);
            UpdatePeak(collectionName, current);
            try
            {
                if (GetDelay > TimeSpan.Zero)
                    await Task.Delay(GetDelay);
                return await _inner.GetAsync<T>(collectionName, id);
            }
            finally
            {
                _current.AddOrUpdate(collectionName, 0, (_, count) => count - 1);
            }
        }

        public Task<T?> GetByNameAsync<T>(string collectionName, string name) where T : class
            => _inner.GetByNameAsync<T>(collectionName, name);

        public Task<List<T>> ListAsync<T>(string collectionName) where T : class
        {
            _lists.AddOrUpdate(collectionName, 1, (_, count) => count + 1);
            return _inner.ListAsync<T>(collectionName);
        }

        public Task<string> CreateAsync<T>(string collectionName, string name, T document, bool indexByDocumentId = false) where T : class
            => _inner.CreateAsync(collectionName, name, document, indexByDocumentId);

        public Task UseDocumentIdsAsIndexAsync(string collectionName)
            => _inner.UseDocumentIdsAsIndexAsync(collectionName);

        public Task UpdateAsync<T>(string collectionName, string id, T document) where T : class
            => _inner.UpdateAsync(collectionName, id, document);

        public Task PutAsync<T>(string collectionName, string id, T document, string? indexKey = null) where T : class
            => _inner.PutAsync(collectionName, id, document, indexKey);

        public Task DeleteAsync(string collectionName, string id)
            => _inner.DeleteAsync(collectionName, id);

        public Task<bool> ExistsAsync(string collectionName, string id)
            => _inner.ExistsAsync(collectionName, id);

        public Task DeleteCollectionAsync(string collectionName)
            => _inner.DeleteCollectionAsync(collectionName);

        public Task<int> RebuildIndexAsync(string collectionName)
            => _inner.RebuildIndexAsync(collectionName);

        public Task<Dictionary<string, string>> GetIndexAsync(string collectionName)
            => _inner.GetIndexAsync(collectionName);

        private void UpdatePeak(string collection, int current)
        {
            while (true)
            {
                var peak = PeakConcurrentGets(collection);
                if (current <= peak)
                    return;
                if (_peak.TryAdd(collection, current))
                    return;
                if (_peak.TryUpdate(collection, current, peak))
                    return;
            }
        }
    }
}
