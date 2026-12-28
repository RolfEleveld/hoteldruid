using System.Collections.Concurrent;
using HotelDruid.Api.Models;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace HotelDruid.Api.Services.Tests;

public class StayIndexKeyValueStoreDecoratorTests : IAsyncLifetime
{
    private string _tempDataRoot = null!;
    private FileKeyValueStore _fileStore = null!;
    private TrackingKeyValueStore _tracking = null!;
    private ClientIndexKeyValueStoreDecorator _store = null!;

    public async Task InitializeAsync()
    {
        _tempDataRoot = Path.Combine(Path.GetTempPath(), "stay-index-" + Guid.NewGuid().ToString("N"));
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
        Assert.False(_store.IsWarmFor("booking_costs"));
        Assert.False(_store.IsWarmFor("booking_guests"));
        Assert.Equal(0, _store.CachedCount("booking_costs"));
        Assert.Equal(0, _store.CachedCount("booking_guests"));
        Assert.Equal(0, _tracking.GetCount("booking_costs"));
        Assert.Equal(0, _tracking.GetCount("booking_guests"));
    }

    [Fact]
    public async Task FirstStayChargeRead_WarmsOnlyBookingCosts()
    {
        var id = await SeedCostAsync(2026, "stay-1", 25);
        _tracking.Reset();

        var cost = await _store.GetAsync<BookingCostStorageModel>("booking_costs", id);

        Assert.True(_store.IsWarmFor("booking_costs"));
        Assert.False(_store.IsWarmFor("booking_guests"));
        Assert.False(_store.IsWarm);
        Assert.Equal(25, cost?.Amount);
        Assert.Equal(1, _store.CachedCount("booking_costs"));
        Assert.True(_tracking.GetCount("booking_costs") >= 1);
    }

    [Fact]
    public async Task WarmStayReads_DoNotReloadFiles()
    {
        var costId = await SeedCostAsync(2026, "stay-1", 10);
        var guestId = await SeedGuestAsync(2026, "stay-1", "guest-1");
        await _store.GetAsync<BookingCostStorageModel>("booking_costs", costId);
        await _store.GetAsync<BookingGuestStorageModel>("booking_guests", guestId);
        _tracking.Reset();

        var costs = await _store.ListAsync<BookingCostStorageModel>("booking_costs");
        var guests = await _store.ListAsync<BookingGuestStorageModel>("booking_guests");
        var costAgain = await _store.GetAsync<BookingCostStorageModel>("booking_costs", costId);
        var guestAgain = await _store.GetAsync<BookingGuestStorageModel>("booking_guests", guestId);

        Assert.Single(costs);
        Assert.Single(guests);
        Assert.Equal(10, costAgain?.Amount);
        Assert.Equal("guest-1", guestAgain?.ClientId);
        Assert.Equal(0, _tracking.GetCount("booking_costs"));
        Assert.Equal(0, _tracking.GetCount("booking_guests"));
        Assert.Equal(0, _tracking.ListCount("booking_costs"));
        Assert.Equal(0, _tracking.ListCount("booking_guests"));
    }

    [Fact]
    public async Task WarmUp_LoadsStayChargesInParallel()
    {
        const int count = 24;
        for (var i = 0; i < count; i++)
            await SeedCostAsync(2026, "stay-" + i, i);

        _tracking.Reset();
        _tracking.GetDelay = TimeSpan.FromMilliseconds(40);

        var listed = await _store.ListAsync<BookingCostStorageModel>("booking_costs");

        Assert.Equal(count, listed.Count);
        Assert.True(_tracking.PeakConcurrentGets("booking_costs") > 1, "Expected parallel stay-charge file reads during warm-up.");
        Assert.True(_tracking.PeakConcurrentGets("booking_costs") <= ClientIndexKeyValueStoreDecorator.LoadParallelism);
    }

    [Fact]
    public async Task StayChargeCreateUpdateDelete_StayConsistentWithDiskFiles()
    {
        var id = await _store.CreateAsync("booking_costs", "2026_cost1", new BookingCostStorageModel
        {
            Year = 2026,
            BookingId = "stay-1",
            Amount = 15,
            Description = "Breakfast"
        });

        Assert.Equal("Breakfast", (await _fileStore.GetAsync<BookingCostStorageModel>("booking_costs", id))?.Description);
        Assert.Equal(15, (await _store.GetAsync<BookingCostStorageModel>("booking_costs", id))?.Amount);

        await _store.UpdateAsync("booking_costs", id, new BookingCostStorageModel
        {
            Year = 2026,
            BookingId = "stay-1",
            Amount = 40,
            Description = "Breakfast and parking"
        });

        Assert.Equal(40, (await _fileStore.GetAsync<BookingCostStorageModel>("booking_costs", id))?.Amount);
        Assert.Equal("Breakfast and parking", (await _store.GetAsync<BookingCostStorageModel>("booking_costs", id))?.Description);

        await _store.DeleteAsync("booking_costs", id);

        Assert.False(await _fileStore.ExistsAsync("booking_costs", id));
        Assert.False(await _store.ExistsAsync("booking_costs", id));
        Assert.Null(await _store.GetAsync<BookingCostStorageModel>("booking_costs", id));
    }

    [Fact]
    public async Task StayGuestCreateUpdateDelete_StayConsistentWithDiskFiles()
    {
        var id = await _store.CreateAsync("booking_guests", "2026_guest1", new BookingGuestStorageModel
        {
            Year = 2026,
            BookingId = "stay-1",
            ClientId = "guest-1",
            GuestNumber = 1
        });

        Assert.Equal("guest-1", (await _fileStore.GetAsync<BookingGuestStorageModel>("booking_guests", id))?.ClientId);
        Assert.Equal(1, (await _store.GetAsync<BookingGuestStorageModel>("booking_guests", id))?.GuestNumber);

        await _store.UpdateAsync("booking_guests", id, new BookingGuestStorageModel
        {
            Year = 2026,
            BookingId = "stay-1",
            ClientId = "guest-1",
            GuestNumber = 2,
            CardState = "checked"
        });

        Assert.Equal(2, (await _fileStore.GetAsync<BookingGuestStorageModel>("booking_guests", id))?.GuestNumber);
        Assert.Equal("checked", (await _store.GetAsync<BookingGuestStorageModel>("booking_guests", id))?.CardState);

        await _store.DeleteAsync("booking_guests", id);

        Assert.False(await _fileStore.ExistsAsync("booking_guests", id));
        Assert.False(await _store.ExistsAsync("booking_guests", id));
        Assert.Null(await _store.GetAsync<BookingGuestStorageModel>("booking_guests", id));
    }

    [Fact]
    public async Task PutAsync_UpdatesStayIndexesForReplicationWrites()
    {
        await _store.ListAsync<BookingCostStorageModel>("booking_costs");
        await _store.ListAsync<BookingGuestStorageModel>("booking_guests");

        await _store.PutAsync("booking_costs", "costput1", new BookingCostStorageModel
        {
            Year = 2026,
            BookingId = "stay-put",
            Amount = 12
        }, "2026_costput1");
        await _store.PutAsync("booking_guests", "guestput1", new BookingGuestStorageModel
        {
            Year = 2026,
            BookingId = "stay-put",
            ClientId = "guest-put",
            GuestNumber = 1
        }, "2026_guestput1");

        Assert.Equal(12, (await _store.GetAsync<BookingCostStorageModel>("booking_costs", "costput1"))?.Amount);
        Assert.Equal("guest-put", (await _fileStore.GetAsync<BookingGuestStorageModel>("booking_guests", "guestput1"))?.ClientId);

        await _store.PutAsync("booking_costs", "costput1", new BookingCostStorageModel
        {
            Year = 2026,
            BookingId = "stay-put",
            Amount = 18
        }, "2026_costput1");

        Assert.Equal(18, (await _store.GetAsync<BookingCostStorageModel>("booking_costs", "costput1"))?.Amount);
        Assert.Equal(18, (await _fileStore.GetAsync<BookingCostStorageModel>("booking_costs", "costput1"))?.Amount);
    }

    [Fact]
    public async Task ReturnedStayCharge_IsAClone()
    {
        var id = await SeedCostAsync(2026, "stay-clone", 9);
        var first = await _store.GetAsync<BookingCostStorageModel>("booking_costs", id);
        Assert.NotNull(first);
        first!.Amount = 99;
        first.DeletedAt = DateTime.UtcNow;
        first.Description = "Mutated";

        var second = await _store.GetAsync<BookingCostStorageModel>("booking_costs", id);
        Assert.Equal(9, second?.Amount);
        Assert.Null(second?.DeletedAt);
        Assert.Null(second?.Description);
    }

    [Fact]
    public async Task ConcurrentStayReadsAndWrites_KeepIndexesAlignedWithDisk()
    {
        var costIds = new ConcurrentBag<string>();
        var guestIds = new ConcurrentBag<string>();
        for (var i = 0; i < 8; i++)
        {
            costIds.Add(await SeedCostAsync(2026, "seed-" + i, i));
            guestIds.Add(await SeedGuestAsync(2026, "seed-" + i, "guest-" + i));
        }

        await _store.ListAsync<BookingCostStorageModel>("booking_costs");
        await _store.ListAsync<BookingGuestStorageModel>("booking_guests");

        var errors = new ConcurrentBag<Exception>();
        var tasks = new List<Task>();
        for (var round = 0; round < 4; round++)
        {
            for (var i = 0; i < 16; i++)
            {
                var n = (round * 16) + i;
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        costIds.Add(await _store.CreateAsync("booking_costs", "2026_live" + n, new BookingCostStorageModel
                        {
                            Year = 2026,
                            BookingId = "live-" + n,
                            Amount = n
                        }));
                        guestIds.Add(await _store.CreateAsync("booking_guests", "2026_live" + n, new BookingGuestStorageModel
                        {
                            Year = 2026,
                            BookingId = "live-" + n,
                            ClientId = "live-guest-" + n,
                            GuestNumber = 1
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
                        _ = await _store.ListAsync<BookingCostStorageModel>("booking_costs");
                        _ = await _store.ListAsync<BookingGuestStorageModel>("booking_guests");
                        _ = await _store.ListIndexedAsync<BookingCostStorageModel>("booking_costs");
                        _ = await _store.GetIndexAsync("booking_guests");
                    }
                    catch (Exception ex)
                    {
                        errors.Add(ex);
                    }
                }));
            }
        }

        await Task.WhenAll(tasks);
        Assert.Empty(errors);

        var costSnapshot = costIds.ToArray();
        var guestSnapshot = guestIds.ToArray();
        await _store.UpdateAsync("booking_costs", costSnapshot[0], new BookingCostStorageModel { Year = 2026, BookingId = "seed-0", Amount = 77 });
        await _store.DeleteAsync("booking_guests", guestSnapshot[0]);

        var listedCosts = await _store.ListAsync<BookingCostStorageModel>("booking_costs");
        var diskCosts = await _fileStore.ListAsync<BookingCostStorageModel>("booking_costs");
        var listedGuests = await _store.ListAsync<BookingGuestStorageModel>("booking_guests");
        var diskGuests = await _fileStore.ListAsync<BookingGuestStorageModel>("booking_guests");

        Assert.Equal(diskCosts.Count, listedCosts.Count);
        Assert.Equal(diskGuests.Count, listedGuests.Count);
        Assert.Equal(77, (await _store.GetAsync<BookingCostStorageModel>("booking_costs", costSnapshot[0]))?.Amount);
        Assert.False(await _store.ExistsAsync("booking_guests", guestSnapshot[0]));
        Assert.False(await _fileStore.ExistsAsync("booking_guests", guestSnapshot[0]));
    }

    [Fact]
    public async Task ConcurrentStayDeletesAndLists_StayAlignedWithDisk()
    {
        var guestIds = new List<string>();
        for (var i = 0; i < 24; i++)
            guestIds.Add(await SeedGuestAsync(2026, "del-" + i, "guest-del-" + i));

        await _store.ListAsync<BookingGuestStorageModel>("booking_guests");

        var errors = new ConcurrentBag<Exception>();
        var tasks = new List<Task>();
        foreach (var id in guestIds.Take(12))
        {
            var guestId = id;
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    await _store.DeleteAsync("booking_guests", guestId);
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            }));
        }

        for (var i = 0; i < 24; i++)
        {
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    _ = await _store.ListAsync<BookingGuestStorageModel>("booking_guests");
                    _ = await _store.ListIndexedAsync<BookingGuestStorageModel>("booking_guests");
                    foreach (var id in guestIds)
                        _ = await _store.GetAsync<BookingGuestStorageModel>("booking_guests", id);
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            }));
        }

        tasks.Add(Task.Run(async () =>
        {
            try
            {
                await _store.ReloadAllAsync();
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        }));

        await Task.WhenAll(tasks);
        Assert.Empty(errors);

        var listed = await _store.ListAsync<BookingGuestStorageModel>("booking_guests");
        var disk = await _fileStore.ListAsync<BookingGuestStorageModel>("booking_guests");
        Assert.Equal(disk.Count, listed.Count);
        Assert.Equal(12, listed.Count);
        foreach (var id in guestIds.Take(12))
        {
            Assert.False(await _store.ExistsAsync("booking_guests", id));
            Assert.False(await _fileStore.ExistsAsync("booking_guests", id));
        }
    }

    [Fact]
    public async Task DeleteCollection_ClearsStayMemoryAndDisk()
    {
        await SeedCostAsync(2026, "gone", 5);
        await SeedGuestAsync(2026, "gone", "guest-gone");
        await _store.ListAsync<BookingCostStorageModel>("booking_costs");
        await _store.ListAsync<BookingGuestStorageModel>("booking_guests");

        await _store.DeleteCollectionAsync("booking_costs");
        await _store.DeleteCollectionAsync("booking_guests");

        Assert.Empty(await _store.ListAsync<BookingCostStorageModel>("booking_costs"));
        Assert.Empty(await _fileStore.ListAsync<BookingCostStorageModel>("booking_costs"));
        Assert.Empty(await _store.ListAsync<BookingGuestStorageModel>("booking_guests"));
        Assert.Empty(await _fileStore.ListAsync<BookingGuestStorageModel>("booking_guests"));
        Assert.True(_store.IsWarmFor("booking_costs"));
        Assert.True(_store.IsWarmFor("booking_guests"));
        Assert.Equal(0, _store.CachedCount("booking_costs"));
        Assert.Equal(0, _store.CachedCount("booking_guests"));
    }

    private Task<string> SeedCostAsync(int year, string bookingId, double amount)
        => _fileStore.CreateAsync("booking_costs", year + "_" + Guid.NewGuid().ToString("N"), new BookingCostStorageModel
        {
            Year = year,
            BookingId = bookingId,
            Amount = amount
        });

    private Task<string> SeedGuestAsync(int year, string bookingId, string clientId)
        => _fileStore.CreateAsync("booking_guests", year + "_" + Guid.NewGuid().ToString("N"), new BookingGuestStorageModel
        {
            Year = year,
            BookingId = bookingId,
            ClientId = clientId,
            GuestNumber = 1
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
