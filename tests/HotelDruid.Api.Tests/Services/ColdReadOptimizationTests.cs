using System.Text.Json;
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
        Assert.False(File.Exists(CachePath("clients")));

        _store.Dispose();
        _tracking.Reset();
        _store = new ClientIndexKeyValueStoreDecorator(_tracking, _tempDataRoot);

        var listed = await _store.ListAsync<ClientStorageModel>("clients");
        Assert.Equal(5, listed.Count);
        Assert.True(_tracking.ClientGetCount >= 5);
        Assert.True(File.Exists(CachePath("clients")));
    }

    [Fact]
    public async Task Cache_IsIgnoredWhenAFileStampNoLongerMatches()
    {
        var ids = await SeedGuestsAsync(3);
        await _store.ListAsync<ClientStorageModel>("clients");
        var cachePath = CachePath("clients");
        var cached = await File.ReadAllBytesAsync(cachePath);
        var guestPath = Directory.GetFiles(Path.Combine(_tempDataRoot, "collections", "clients"), "*.json")
            .Single(path => !StoreLayout.IsCollectionMetaFile(Path.GetFileName(path)) && Path.GetFileNameWithoutExtension(path) == ids[1]);
        var cacheWritten = File.GetLastWriteTimeUtc(cachePath);

        await _fileStore.UpdateAsync("clients", ids[1], new ClientStorageModel
        {
            LastName = "Changed",
            FirstName = "SameTick"
        });
        await File.WriteAllBytesAsync(cachePath, cached);
        File.SetLastWriteTimeUtc(guestPath, cacheWritten);
        File.SetLastWriteTimeUtc(cachePath, cacheWritten);

        _store.Dispose();
        _tracking.Reset();
        _store = new ClientIndexKeyValueStoreDecorator(_tracking, _tempDataRoot);

        var listed = await _store.ListAsync<ClientStorageModel>("clients");
        Assert.Equal(3, listed.Count);
        Assert.Contains(listed, guest => guest.LastName == "Changed" && guest.FirstName == "SameTick");
        Assert.True(_tracking.ClientGetCount >= 3);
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
    public async Task GeneratedScenario_StaysAlreadyHaveConfirmationNumbers_AndBackfillWritesNothing()
    {
        var root = Path.Combine(Path.GetTempPath(), "cold-read-scenario-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            ScenarioWriter.Write(root, new ScenarioRequest(
                new DateOnly(2024, 6, 1),
                new DateOnly(2024, 6, 20),
                4,
                0.67,
                20261114));

            var bookingFiles = Directory.GetFiles(Path.Combine(root, "collections", "bookings"), "*.json", SearchOption.AllDirectories)
                .Where(path => !StoreLayout.IsCollectionMetaFile(Path.GetFileName(path)))
                .ToList();
            Assert.NotEmpty(bookingFiles);

            var numbers = new HashSet<long>();
            foreach (var file in bookingFiles)
            {
                using var document = JsonDocument.Parse(await File.ReadAllTextAsync(file));
                Assert.True(document.RootElement.TryGetProperty("confirmationNumber", out var number));
                Assert.True(number.GetInt64() > 0);
                Assert.True(numbers.Add(number.GetInt64()));
            }

            Assert.Equal(bookingFiles.Count, numbers.Count);
            Assert.Equal(1, numbers.Min());
            Assert.Equal(bookingFiles.Count, numbers.Max());

            var cachePath = Path.Combine(root, "collections", "bookings", StoreLayout.CacheFileName);
            Assert.True(File.Exists(cachePath));
            var cacheJson = await File.ReadAllTextAsync(cachePath);
            Assert.Contains("confirmationNumber", cacheJson, StringComparison.OrdinalIgnoreCase);
            var cacheWritten = File.GetLastWriteTimeUtc(cachePath);
            var cacheBytes = await File.ReadAllBytesAsync(cachePath);

            var seqIndexPath = Path.Combine(root, "collections", "booking_confirmation_seq", "_index.json");
            Assert.True(File.Exists(seqIndexPath));
            using (var seqIndex = JsonDocument.Parse(await File.ReadAllTextAsync(seqIndexPath)))
            {
                Assert.True(seqIndex.RootElement.TryGetProperty("next", out var seqId));
                var seqFile = StoreLayout.DocumentPath(Path.Combine(root, "collections", "booking_confirmation_seq"), seqId.GetString()!);
                using var seqDoc = JsonDocument.Parse(await File.ReadAllTextAsync(seqFile));
                Assert.Equal(bookingFiles.Count + 1, seqDoc.RootElement.GetProperty("next").GetInt64());
            }

            var fileStore = new FileKeyValueStore(root, new Mock<ILogger<FileKeyValueStore>>().Object);
            var tracking = new WriteTrackingStore(fileStore);
            using var indexed = new ClientIndexKeyValueStoreDecorator(tracking, root);
            var bookings = new BookingService(indexed);
            _ = await indexed.ListAsync<BookingStorageModel>("bookings");
            Assert.True(File.Exists(cachePath));

            tracking.ResetWrites();
            await bookings.AssignMissingNumbersAsync();

            Assert.Equal(0, tracking.BookingWrites);
            Assert.Equal(0, tracking.SequenceWrites);
            Assert.True(File.Exists(cachePath));
            Assert.Equal(cacheWritten, File.GetLastWriteTimeUtc(cachePath));
            Assert.Equal(cacheBytes, await File.ReadAllBytesAsync(cachePath));

            var listed = await indexed.ListAsync<BookingStorageModel>("bookings");
            Assert.Equal(bookingFiles.Count, listed.Count);
            Assert.All(listed, booking => Assert.True(booking.ConfirmationNumber > 0));
            fileStore.Dispose();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task BookingsWithoutConfirmationNumbers_AreStillBackfilled()
    {
        var id = await _fileStore.CreateAsync("bookings", "2026_stay1", new BookingStorageModel
        {
            Year = 2026,
            ClientId = "guest1",
            RoomId = "room1",
            ArrivalDate = new DateOnly(2026, 6, 1),
            DepartureDate = new DateOnly(2026, 6, 4),
            Status = "Confirmed"
        });

        var bookings = new BookingService(_store);
        await bookings.AssignMissingNumbersAsync();

        var stored = await _fileStore.GetAsync<BookingStorageModel>("bookings", id);
        Assert.True(stored?.ConfirmationNumber > 0);
        var seq = await _fileStore.GetByNameAsync<ConfirmationSequenceStorage>("booking_confirmation_seq", "next");
        Assert.True(seq?.Next > stored!.ConfirmationNumber);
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
        private int _clientGets;
        private int _costGets;
        public int ClientGetCount => _clientGets;
        public int CostGetCount => _costGets;

        public TrackingStore(IKeyValueStore inner) => _inner = inner;

        public void Reset()
        {
            _clientGets = 0;
            _costGets = 0;
        }

        public Task<T?> GetAsync<T>(string collectionName, string id) where T : class
        {
            if (collectionName == "clients")
                Interlocked.Increment(ref _clientGets);
            if (collectionName == "booking_costs")
                Interlocked.Increment(ref _costGets);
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

    private sealed class WriteTrackingStore : IKeyValueStore
    {
        private readonly IKeyValueStore _inner;
        public int BookingWrites { get; private set; }
        public int SequenceWrites { get; private set; }

        public WriteTrackingStore(IKeyValueStore inner) => _inner = inner;

        public void ResetWrites()
        {
            BookingWrites = 0;
            SequenceWrites = 0;
        }

        public Task<T?> GetAsync<T>(string collectionName, string id) where T : class
            => _inner.GetAsync<T>(collectionName, id);

        public Task<T?> GetByNameAsync<T>(string collectionName, string name) where T : class
            => _inner.GetByNameAsync<T>(collectionName, name);

        public Task<List<T>> ListAsync<T>(string collectionName) where T : class
            => _inner.ListAsync<T>(collectionName);

        public Task<string> CreateAsync<T>(string collectionName, string name, T document, bool indexByDocumentId = false) where T : class
        {
            CountWrite(collectionName);
            return _inner.CreateAsync(collectionName, name, document, indexByDocumentId);
        }

        public Task UseDocumentIdsAsIndexAsync(string collectionName)
            => _inner.UseDocumentIdsAsIndexAsync(collectionName);

        public Task UpdateAsync<T>(string collectionName, string id, T document) where T : class
        {
            CountWrite(collectionName);
            return _inner.UpdateAsync(collectionName, id, document);
        }

        public Task PutAsync<T>(string collectionName, string id, T document, string? indexKey = null) where T : class
        {
            CountWrite(collectionName);
            return _inner.PutAsync(collectionName, id, document, indexKey);
        }

        public Task DeleteAsync(string collectionName, string id)
        {
            CountWrite(collectionName);
            return _inner.DeleteAsync(collectionName, id);
        }

        public Task<bool> ExistsAsync(string collectionName, string id)
            => _inner.ExistsAsync(collectionName, id);

        public Task DeleteCollectionAsync(string collectionName)
            => _inner.DeleteCollectionAsync(collectionName);

        public Task<int> RebuildIndexAsync(string collectionName)
            => _inner.RebuildIndexAsync(collectionName);

        public Task<Dictionary<string, string>> GetIndexAsync(string collectionName)
            => _inner.GetIndexAsync(collectionName);

        private void CountWrite(string collectionName)
        {
            if (collectionName == "bookings")
                BookingWrites++;
            if (collectionName == "booking_confirmation_seq")
                SequenceWrites++;
        }
    }
}
