using HotelDruid.Api.Models;
using HotelDruid.Shared;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace HotelDruid.Api.Services.Tests;

public class ColdReadOptimizationTests : IAsyncLifetime
{
    private string _tempDataRoot = null!;
    private FileKeyValueStore _fileStore = null!;
    private TrackingStore _tracking = null!;
    private ClientIndexKeyValueStoreDecorator _store = null!;
    private LedgerRepository _ledger = null!;

    public Task InitializeAsync()
    {
        _tempDataRoot = Path.Combine(Path.GetTempPath(), "cold-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDataRoot);
        _fileStore = new FileKeyValueStore(_tempDataRoot, new Mock<ILogger<FileKeyValueStore>>().Object);
        _tracking = new TrackingStore(_fileStore);
        _store = new ClientIndexKeyValueStoreDecorator(_tracking, _tempDataRoot);
        _ledger = new LedgerRepository(_tempDataRoot, new Mock<ILogger<LedgerRepository>>().Object);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _store.Dispose();
        _fileStore.Dispose();
        _ledger.Dispose();
        if (Directory.Exists(_tempDataRoot))
            Directory.Delete(_tempDataRoot, recursive: true);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task ColdRead_WithoutCache_MatchesFileStore_ThenWritesCache()
    {
        var ids = await SeedGuestsAsync(8);
        _tracking.Reset();

        var listed = await _store.ListAsync<ClientStorageModel>("clients");
        var disk = await _fileStore.ListAsync<ClientStorageModel>("clients");

        Assert.Equal(disk.Count, listed.Count);
        Assert.Equal(ids.Count, listed.Count);
        Assert.True(_tracking.ClientGetCount >= ids.Count);
        Assert.True(File.Exists(CachePath("clients")));
        foreach (var guest in listed)
            Assert.Contains(disk, stored => stored.LastName == guest.LastName && stored.FirstName == guest.FirstName);
    }

    [Fact]
    public async Task ColdRead_WithCache_OpensFarFewerDocumentFiles()
    {
        var ids = await SeedGuestsAsync(12);
        await _store.ListAsync<ClientStorageModel>("clients");
        Assert.True(File.Exists(CachePath("clients")));

        _store.Dispose();
        _tracking.Reset();
        _store = new ClientIndexKeyValueStoreDecorator(_tracking, _tempDataRoot);

        var listed = await _store.ListAsync<ClientStorageModel>("clients");
        var byId = await _store.GetAsync<ClientStorageModel>("clients", ids[0]);

        Assert.Equal(ids.Count, listed.Count);
        Assert.Equal("Guest0", byId?.FirstName);
        Assert.Equal(0, _tracking.ClientGetCount);
        Assert.True(_tracking.ClientGetCount < ids.Count);
    }

    [Fact]
    public async Task MissingCache_RebuildsFromIndividualFiles()
    {
        await SeedGuestsAsync(5);
        await _store.ListAsync<ClientStorageModel>("clients");
        File.Delete(CachePath("clients"));

        _store.Dispose();
        _tracking.Reset();
        _store = new ClientIndexKeyValueStoreDecorator(_tracking, _tempDataRoot);

        var listed = await _store.ListAsync<ClientStorageModel>("clients");
        Assert.Equal(5, listed.Count);
        Assert.True(_tracking.ClientGetCount >= 5);
        Assert.True(File.Exists(CachePath("clients")));
    }

    [Fact]
    public async Task StaleCache_IsIgnoredWhenAFileIsNewerOrMissing()
    {
        var ids = await SeedGuestsAsync(4);
        await _store.ListAsync<ClientStorageModel>("clients");

        await _fileStore.UpdateAsync("clients", ids[1], new ClientStorageModel
        {
            LastName = "Changed",
            FirstName = "OnDisk"
        });
        File.WriteAllText(CachePath("clients"), """{"version":1,"entryCount":4,"documents":{}}""");

        _store.Dispose();
        _tracking.Reset();
        _store = new ClientIndexKeyValueStoreDecorator(_tracking, _tempDataRoot);

        var listed = await _store.ListAsync<ClientStorageModel>("clients");
        Assert.Equal(4, listed.Count);
        Assert.Contains(listed, guest => guest.LastName == "Changed" && guest.FirstName == "OnDisk");
        Assert.True(_tracking.ClientGetCount >= 4);
    }

    [Fact]
    public async Task CorruptCache_FallsBackToEntityFiles()
    {
        await SeedGuestsAsync(3);
        Directory.CreateDirectory(Path.Combine(_tempDataRoot, "collections", "clients"));
        File.WriteAllText(CachePath("clients"), "{not-json");

        var listed = await _store.ListAsync<ClientStorageModel>("clients");
        Assert.Equal(3, listed.Count);
        Assert.True(File.Exists(CachePath("clients")));
        var rewritten = File.ReadAllText(CachePath("clients"));
        Assert.Contains("\"documents\"", rewritten, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WritesAndDeletes_StayEquivalentAfterColdReload()
    {
        var keep = await SeedGuestAsync("Keep", "One");
        var drop = await SeedGuestAsync("Drop", "Two");
        await _store.ListAsync<ClientStorageModel>("clients");

        await _store.UpdateAsync("clients", keep, new ClientStorageModel { LastName = "Keep", FirstName = "Updated" });
        await _store.DeleteAsync("clients", drop);
        var created = await _store.CreateAsync("clients", "New_3", new ClientStorageModel { LastName = "New", FirstName = "Three" });
        Assert.False(File.Exists(CachePath("clients")));

        _store.Dispose();
        _tracking.Reset();
        _store = new ClientIndexKeyValueStoreDecorator(_tracking, _tempDataRoot);

        var listed = await _store.ListAsync<ClientStorageModel>("clients");
        Assert.Equal(2, listed.Count);
        Assert.Equal("Updated", (await _store.GetAsync<ClientStorageModel>("clients", keep))?.FirstName);
        Assert.Equal("Three", (await _store.GetAsync<ClientStorageModel>("clients", created))?.FirstName);
        Assert.Null(await _store.GetAsync<ClientStorageModel>("clients", drop));

        var disk = await _fileStore.ListAsync<ClientStorageModel>("clients");
        Assert.Equal(disk.Count, listed.Count);
        Assert.True(_tracking.ClientGetCount >= 2);
        Assert.True(File.Exists(CachePath("clients")));
    }

    [Fact]
    public async Task BulkUpdates_DoNotRewriteTheReadCacheOnEveryWrite()
    {
        var ids = await SeedGuestsAsync(8);
        await _store.ListAsync<ClientStorageModel>("clients");
        Assert.True(File.Exists(CachePath("clients")));

        foreach (var id in ids)
        {
            await _store.UpdateAsync("clients", id, new ClientStorageModel
            {
                LastName = "Bulk",
                FirstName = id
            });
        }

        Assert.False(File.Exists(CachePath("clients")));
        var listed = await _store.ListAsync<ClientStorageModel>("clients");
        Assert.Equal(8, listed.Count);
        Assert.All(listed, guest => Assert.Equal("Bulk", guest.LastName));
    }

    [Fact]
    public async Task StayCharges_ColdCacheRead_MatchesDiskAndSkipsPerRowOpens()
    {
        for (var i = 0; i < 6; i++)
        {
            var id = "cost" + i;
            await _fileStore.PutAsync("booking_costs", id, new BookingCostStorageModel
            {
                Year = 2026,
                BookingId = "stay" + i,
                Amount = 10 + i,
                Description = "Charge " + i
            }, "2026_" + id);
        }

        await _store.ListAsync<BookingCostStorageModel>("booking_costs");
        _store.Dispose();
        _tracking.Reset();
        _store = new ClientIndexKeyValueStoreDecorator(_tracking, _tempDataRoot);

        var listed = await _store.ListIndexedAsync<BookingCostStorageModel>("booking_costs");
        Assert.Equal(6, listed.Count);
        Assert.Equal(0, _tracking.CostGetCount);
        Assert.True(File.Exists(CachePath("booking_costs")));
    }

    [Fact]
    public async Task LedgerSnapshot_ColdRead_DoesNotOpenSequenceFilesCoveredByTheSnapshot()
    {
        var day = new DateTime(2026, 7, 4, 0, 0, 0, DateTimeKind.Utc);
        var first = await _ledger.AppendEntryAsync(day, new LedgerEntry { EntryType = "charge", Amount = 40, Debit = 40 });
        var second = await _ledger.AppendEntryAsync(day, new LedgerEntry { EntryType = "payment", Amount = -40, Credit = 40 });
        await _ledger.SaveSnapshotAsync(day, new LedgerSnapshot
        {
            Date = day,
            Timestamp = day,
            SequenceAt = 2,
            Entries = [first, second]
        });

        _ledger.SequenceFileReads = 0;
        var consolidated = await _ledger.GetConsolidatedAsync(day);

        Assert.Equal(2, consolidated.Count);
        Assert.Equal(0, _ledger.SequenceFileReads);

        var later = await _ledger.AppendEntryAsync(day, new LedgerEntry { EntryType = "extra", Amount = 5, Debit = 5 });
        _ledger.SequenceFileReads = 0;
        var withLater = await _ledger.GetConsolidatedAsync(day);
        Assert.Equal(3, withLater.Count);
        Assert.Equal(later.Id, withLater[^1].Id);
        Assert.Equal(1, _ledger.SequenceFileReads);
    }

    [Fact]
    public async Task LedgerWithoutSnapshot_StillReadsSequenceFiles()
    {
        var day = new DateTime(2026, 7, 5, 0, 0, 0, DateTimeKind.Utc);
        await _ledger.AppendEntryAsync(day, new LedgerEntry { EntryType = "charge", Amount = 12, Debit = 12 });
        await _ledger.AppendEntryAsync(day, new LedgerEntry { EntryType = "payment", Amount = -12, Credit = 12 });

        _ledger.SequenceFileReads = 0;
        var consolidated = await _ledger.GetConsolidatedAsync(day);

        Assert.Equal(2, consolidated.Count);
        Assert.Equal(2, _ledger.SequenceFileReads);
    }

    private async Task<List<string>> SeedGuestsAsync(int count)
    {
        var ids = new List<string>();
        for (var i = 0; i < count; i++)
            ids.Add(await SeedGuestAsync("Guest" + i, "Guest" + i));
        return ids;
    }

    private Task<string> SeedGuestAsync(string lastName, string firstName)
        => _fileStore.CreateAsync("clients", lastName + "_" + Guid.NewGuid().ToString("N"), new ClientStorageModel
        {
            LastName = lastName,
            FirstName = firstName
        });

    private string CachePath(string collection)
        => Path.Combine(_tempDataRoot, "collections", collection, StoreLayout.CacheFileName);

    private sealed class TrackingStore : IKeyValueStore
    {
        private readonly IKeyValueStore _inner;
        public int ClientGetCount { get; private set; }
        public int CostGetCount { get; private set; }

        public TrackingStore(IKeyValueStore inner) => _inner = inner;

        public void Reset()
        {
            ClientGetCount = 0;
            CostGetCount = 0;
        }

        public Task<T?> GetAsync<T>(string collectionName, string id) where T : class
        {
            if (collectionName == "clients")
                ClientGetCount++;
            if (collectionName == "booking_costs")
                CostGetCount++;
            return _inner.GetAsync<T>(collectionName, id);
        }

        public Task<T?> GetByNameAsync<T>(string collectionName, string name) where T : class
            => _inner.GetByNameAsync<T>(collectionName, name);

        public Task<List<T>> ListAsync<T>(string collectionName) where T : class
            => _inner.ListAsync<T>(collectionName);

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
    }
}
