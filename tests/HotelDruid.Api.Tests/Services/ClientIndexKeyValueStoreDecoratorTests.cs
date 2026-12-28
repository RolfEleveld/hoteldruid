using System.Collections.Concurrent;
using HotelDruid.Api.Models;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace HotelDruid.Api.Services.Tests;

public class ClientIndexKeyValueStoreDecoratorTests : IAsyncLifetime
{
    private string _tempDataRoot = null!;
    private FileKeyValueStore _fileStore = null!;
    private TrackingKeyValueStore _tracking = null!;
    private ClientIndexKeyValueStoreDecorator _store = null!;

    public async Task InitializeAsync()
    {
        _tempDataRoot = Path.Combine(Path.GetTempPath(), "client-index-" + Guid.NewGuid().ToString("N"));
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
    public void Constructor_DoesNotWarmTheIndex()
    {
        Assert.False(_store.IsWarm);
        Assert.Equal(0, _store.CachedGuestCount);
        Assert.Equal(0, _tracking.ClientGetCount);
        Assert.Equal(0, _tracking.ClientListCount);
    }

    [Fact]
    public async Task FirstRead_WarmsIndexFromDisk()
    {
        var id = await SeedGuestAsync("Rossi", "Mario");
        _tracking.Reset();

        Assert.False(_store.IsWarm);
        var guest = await _store.GetAsync<ClientStorageModel>("clients", id);

        Assert.True(_store.IsWarm);
        Assert.Equal("Rossi", guest?.LastName);
        Assert.Equal(1, _store.CachedGuestCount);
        Assert.True(_tracking.ClientGetCount >= 1);
    }

    [Fact]
    public async Task WarmReads_DoNotReloadGuestFiles()
    {
        var first = await SeedGuestAsync("Rossi", "Mario");
        var second = await SeedGuestAsync("Bianchi", "Luca");
        await _store.GetAsync<ClientStorageModel>("clients", first);
        _tracking.Reset();

        var listed = await _store.ListAsync<ClientStorageModel>("clients");
        var again = await _store.GetAsync<ClientStorageModel>("clients", second);
        var exists = await _store.ExistsAsync("clients", first);

        Assert.Equal(2, listed.Count);
        Assert.Equal("Bianchi", again?.LastName);
        Assert.True(exists);
        Assert.Equal(0, _tracking.ClientGetCount);
        Assert.Equal(0, _tracking.ClientListCount);
    }

    [Fact]
    public async Task WarmUp_LoadsGuestsInParallel()
    {
        const int guestCount = 24;
        for (var i = 0; i < guestCount; i++)
            await SeedGuestAsync("Guest" + i, "Test");

        _tracking.Reset();
        _tracking.GetDelay = TimeSpan.FromMilliseconds(40);

        var listed = await _store.ListAsync<ClientStorageModel>("clients");

        Assert.Equal(guestCount, listed.Count);
        Assert.True(_tracking.PeakConcurrentClientGets > 1, "Expected parallel guest file reads during warm-up.");
        Assert.True(_tracking.PeakConcurrentClientGets <= ClientIndexKeyValueStoreDecorator.LoadParallelism);
    }

    [Fact]
    public async Task CreateUpdateDelete_StayConsistentWithDiskFiles()
    {
        var id = await _store.CreateAsync("clients", "Neri_1", new ClientStorageModel
        {
            LastName = "Neri",
            FirstName = "Paolo",
            Email = "paolo@example.com",
            Phones = new List<string> { "111" }
        });

        var createdOnDisk = await _fileStore.GetAsync<ClientStorageModel>("clients", id);
        Assert.Equal("Neri", createdOnDisk?.LastName);
        Assert.Equal("Paolo", (await _store.GetAsync<ClientStorageModel>("clients", id))?.FirstName);

        await _store.UpdateAsync("clients", id, new ClientStorageModel
        {
            LastName = "Neri",
            FirstName = "Paolo",
            Email = "paolo.neri@example.com",
            Phone = "999"
        });

        var updatedOnDisk = await _fileStore.GetAsync<ClientStorageModel>("clients", id);
        var updatedInMemory = await _store.GetAsync<ClientStorageModel>("clients", id);
        Assert.Equal("paolo.neri@example.com", updatedOnDisk?.Email);
        Assert.Equal("paolo.neri@example.com", updatedInMemory?.Email);
        Assert.Equal("999", updatedInMemory?.Phone);

        await _store.DeleteAsync("clients", id);

        Assert.False(await _fileStore.ExistsAsync("clients", id));
        Assert.False(await _store.ExistsAsync("clients", id));
        Assert.Null(await _store.GetAsync<ClientStorageModel>("clients", id));
    }

    [Fact]
    public async Task PutAsync_UpdatesIndexForReplicationWrites()
    {
        await _store.ListAsync<ClientStorageModel>("clients");

        await _store.PutAsync("clients", "guestput1", new ClientStorageModel
        {
            LastName = "Verdi",
            FirstName = "Anna"
        }, "Verdi_guestput1");

        var fromIndex = await _store.GetAsync<ClientStorageModel>("clients", "guestput1");
        var fromDisk = await _fileStore.GetAsync<ClientStorageModel>("clients", "guestput1");
        Assert.Equal("Verdi", fromIndex?.LastName);
        Assert.Equal("Anna", fromDisk?.FirstName);

        await _store.PutAsync("clients", "guestput1", new ClientStorageModel
        {
            LastName = "Verdi",
            FirstName = "Annika"
        }, "Verdi_guestput1");

        Assert.Equal("Annika", (await _store.GetAsync<ClientStorageModel>("clients", "guestput1"))?.FirstName);
        Assert.Equal("Annika", (await _fileStore.GetAsync<ClientStorageModel>("clients", "guestput1"))?.FirstName);
    }

    [Fact]
    public async Task GetByName_UsesWarmedGuest()
    {
        var id = await SeedGuestAsync("Conti", "Sara", "Sara_1");
        var named = await _store.GetByNameAsync<ClientStorageModel>("clients", "Sara_1");
        _tracking.Reset();
        var again = await _store.GetByNameAsync<ClientStorageModel>("clients", "Sara_1");

        Assert.Equal(id, (await _store.GetIndexAsync("clients"))["Sara_1"]);
        Assert.Equal("Sara", named?.FirstName);
        Assert.Equal("Sara", again?.FirstName);
        Assert.Equal(0, _tracking.ClientGetCount);
    }

    [Fact]
    public async Task ReturnedGuest_IsAClone()
    {
        var id = await SeedGuestAsync("Clone", "Test");
        var first = await _store.GetAsync<ClientStorageModel>("clients", id);
        Assert.NotNull(first);
        first!.LastName = "Mutated";
        first.Phones = new List<string> { "000" };

        var second = await _store.GetAsync<ClientStorageModel>("clients", id);
        Assert.Equal("Clone", second?.LastName);
        Assert.Null(second?.Phones);
    }

    [Fact]
    public async Task PeekAndIndexedList_ReturnTheCachedInstanceWithoutCloning()
    {
        var id = await SeedGuestAsync("Peek", "Test");
        var peeked = await _store.PeekAsync<ClientStorageModel>("clients", id);
        var listed = await _store.ListIndexedAsync<ClientStorageModel>("clients");
        Assert.NotNull(peeked);
        Assert.Same(peeked, listed.Single(row => row.Id == id).Document);

        peeked!.LastName = "Mutated";
        var clone = await _store.GetAsync<ClientStorageModel>("clients", id);
        Assert.Equal("Mutated", clone?.LastName);

        clone!.LastName = "CloneOnly";
        Assert.Equal("Mutated", (await _store.PeekAsync<ClientStorageModel>("clients", id))?.LastName);
    }

    [Fact]
    public async Task OtherCollections_PassThroughToInnerStore()
    {
        var id = await _store.CreateAsync("rooms", "Room-1", new RoomStorageModel { Name = "Room-1", Capacity = 2 });
        _tracking.Reset();

        var room = await _store.GetAsync<RoomStorageModel>("rooms", id);
        var listed = await _store.ListAsync<RoomStorageModel>("rooms");

        Assert.Equal("Room-1", room?.Name);
        Assert.Single(listed);
        Assert.False(_store.IsWarm);
        Assert.True(_tracking.RoomGetCount >= 1);
    }

    [Fact]
    public async Task ConcurrentReadsAndWrites_KeepIndexAlignedWithDisk()
    {
        var ids = new ConcurrentBag<string>();
        for (var i = 0; i < 12; i++)
            ids.Add(await SeedGuestAsync("Seed" + i, "Guest"));

        await _store.ListAsync<ClientStorageModel>("clients");

        var errors = new ConcurrentBag<Exception>();
        var tasks = new List<Task>();
        for (var i = 0; i < 20; i++)
        {
            var n = i;
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    var created = await _store.CreateAsync("clients", "Live" + n, new ClientStorageModel
                    {
                        LastName = "Live" + n,
                        FirstName = "Writer"
                    });
                    ids.Add(created);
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
                    _ = await _store.ListAsync<ClientStorageModel>("clients");
                    _ = await _store.ListIndexedAsync<ClientStorageModel>("clients");
                    foreach (var id in ids.Take(4))
                        _ = await _store.GetAsync<ClientStorageModel>("clients", id);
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
        await _store.UpdateAsync("clients", snapshot[0], new ClientStorageModel { LastName = "Seed0", FirstName = "Updated" });
        await _store.DeleteAsync("clients", snapshot[1]);

        var listed = await _store.ListAsync<ClientStorageModel>("clients");
        var disk = await _fileStore.ListAsync<ClientStorageModel>("clients");

        Assert.Equal(disk.Count, listed.Count);
        Assert.Equal("Updated", (await _store.GetAsync<ClientStorageModel>("clients", snapshot[0]))?.FirstName);
        Assert.False(await _store.ExistsAsync("clients", snapshot[1]));
        Assert.False(await _fileStore.ExistsAsync("clients", snapshot[1]));

        foreach (var guest in listed)
        {
            Assert.Contains(disk, stored => stored.LastName == guest.LastName && stored.FirstName == guest.FirstName);
        }
    }

    [Fact]
    public async Task DeleteCollection_ClearsMemoryAndDisk()
    {
        await SeedGuestAsync("Gone", "Guest");
        await _store.ListAsync<ClientStorageModel>("clients");

        await _store.DeleteCollectionAsync("clients");

        Assert.Empty(await _store.ListAsync<ClientStorageModel>("clients"));
        Assert.Empty(await _fileStore.ListAsync<ClientStorageModel>("clients"));
        Assert.True(_store.IsWarm);
        Assert.Equal(0, _store.CachedGuestCount);
    }

    private async Task<string> SeedGuestAsync(string lastName, string firstName, string? key = null)
    {
        return await _fileStore.CreateAsync("clients", key ?? lastName + "_" + Guid.NewGuid().ToString("N"), new ClientStorageModel
        {
            LastName = lastName,
            FirstName = firstName
        });
    }

    private sealed class TrackingKeyValueStore : IKeyValueStore
    {
        private readonly IKeyValueStore _inner;
        private int _clientGets;
        private int _clientLists;
        private int _roomGets;
        private int _currentClientGets;
        private int _peakClientGets;

        public TrackingKeyValueStore(IKeyValueStore inner) => _inner = inner;

        public TimeSpan GetDelay { get; set; }
        public int ClientGetCount => _clientGets;
        public int ClientListCount => _clientLists;
        public int RoomGetCount => _roomGets;
        public int PeakConcurrentClientGets => _peakClientGets;

        public void Reset()
        {
            _clientGets = 0;
            _clientLists = 0;
            _roomGets = 0;
            _currentClientGets = 0;
            _peakClientGets = 0;
        }

        public async Task<T?> GetAsync<T>(string collectionName, string id) where T : class
        {
            if (collectionName == "clients")
            {
                Interlocked.Increment(ref _clientGets);
                var current = Interlocked.Increment(ref _currentClientGets);
                UpdatePeak(current);
                try
                {
                    if (GetDelay > TimeSpan.Zero)
                        await Task.Delay(GetDelay);
                    return await _inner.GetAsync<T>(collectionName, id);
                }
                finally
                {
                    Interlocked.Decrement(ref _currentClientGets);
                }
            }

            if (collectionName == "rooms")
                Interlocked.Increment(ref _roomGets);

            return await _inner.GetAsync<T>(collectionName, id);
        }

        public Task<T?> GetByNameAsync<T>(string collectionName, string name) where T : class
            => _inner.GetByNameAsync<T>(collectionName, name);

        public Task<List<T>> ListAsync<T>(string collectionName) where T : class
        {
            if (collectionName == "clients")
                Interlocked.Increment(ref _clientLists);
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

        private void UpdatePeak(int current)
        {
            while (true)
            {
                var peak = _peakClientGets;
                if (current <= peak)
                    return;
                if (Interlocked.CompareExchange(ref _peakClientGets, current, peak) == peak)
                    return;
            }
        }
    }
}
