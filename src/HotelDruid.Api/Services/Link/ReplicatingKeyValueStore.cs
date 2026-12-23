using HotelDruid.Api.Models;
using HotelDruid.Api.Services;

namespace HotelDruid.Api.Services.Link;

/// <summary>
/// Queues a local save onto the link. A save that came from the feed is already inside <see cref="LinkApply"/> and is not queued.
/// </summary>
public sealed class ReplicatingKeyValueStore : IKeyValueStore, IIndexedReadStore, ICacheReload
{
    private readonly IKeyValueStore _inner;
    private readonly LinkHub _link;

    public ReplicatingKeyValueStore(IKeyValueStore inner, LinkHub link)
    {
        _inner = inner;
        _link = link;
    }

    public bool Indexes(string collectionName)
        => _inner is IIndexedReadStore indexed && indexed.Indexes(collectionName);

    public Task<IReadOnlyList<IndexedDocument<T>>> ListIndexedAsync<T>(string collectionName) where T : class
        => _inner is IIndexedReadStore indexed
            ? indexed.ListIndexedAsync<T>(collectionName)
            : throw new InvalidOperationException($"Collection '{collectionName}' is not indexed in memory.");

    public Task<T?> PeekAsync<T>(string collectionName, string id) where T : class
        => _inner is IIndexedReadStore indexed
            ? indexed.PeekAsync<T>(collectionName, id)
            : _inner.GetAsync<T>(collectionName, id);

    public Task<T?> GetAsync<T>(string collectionName, string id) where T : class => _inner.GetAsync<T>(collectionName, id);
    public Task<T?> GetByNameAsync<T>(string collectionName, string name) where T : class => _inner.GetByNameAsync<T>(collectionName, name);
    public Task<List<T>> ListAsync<T>(string collectionName) where T : class => _inner.ListAsync<T>(collectionName);
    public Task UseDocumentIdsAsIndexAsync(string collectionName) => _inner.UseDocumentIdsAsIndexAsync(collectionName);
    public Task<bool> ExistsAsync(string collectionName, string id) => _inner.ExistsAsync(collectionName, id);
    public Task DeleteCollectionAsync(string collectionName) => _inner.DeleteCollectionAsync(collectionName);
    public Task<int> RebuildIndexAsync(string collectionName) => _inner.RebuildIndexAsync(collectionName);
    public Task<Dictionary<string, string>> GetIndexAsync(string collectionName) => _inner.GetIndexAsync(collectionName);

    public async Task<string> CreateAsync<T>(string collectionName, string name, T document, bool indexByDocumentId = false) where T : class
    {
        var id = await _inner.CreateAsync(collectionName, name, document, indexByDocumentId);
        await _link.NoteDocumentAsync(collectionName, id, "upsert", document, indexByDocumentId ? id : name);
        return id;
    }

    public async Task UpdateAsync<T>(string collectionName, string id, T document) where T : class
    {
        var indexKey = await IndexKeyOfAsync(collectionName, id);
        await _inner.UpdateAsync(collectionName, id, document);
        await _link.NoteDocumentAsync(collectionName, id, "upsert", document, indexKey);
    }

    public async Task PutAsync<T>(string collectionName, string id, T document, string? indexKey = null) where T : class
    {
        await _inner.PutAsync(collectionName, id, document, indexKey);
        await _link.NoteDocumentAsync(collectionName, id, "upsert", document, indexKey);
    }

    public async Task DeleteAsync(string collectionName, string id)
    {
        object? prior = null;
        if (!LinkApply.Active)
            prior = await ReadPriorAsync(collectionName, id);
        await _inner.DeleteAsync(collectionName, id);
        await _link.NoteDocumentAsync(collectionName, id, "delete", prior);
    }

    private async Task<string?> IndexKeyOfAsync(string collectionName, string id)
    {
        var index = await _inner.GetIndexAsync(collectionName);
        foreach (var pair in index)
        {
            if (string.Equals(pair.Value, id, StringComparison.Ordinal))
                return pair.Key;
        }

        return null;
    }

    public Task WarmAsync()
        => _inner is ICacheReload reload ? reload.WarmAsync() : Task.CompletedTask;

    public Task ReloadAsync()
        => _inner is ICacheReload reload ? reload.ReloadAsync() : Task.CompletedTask;

    private async Task<object?> ReadPriorAsync(string collectionName, string id)
    {
        return collectionName switch
        {
            "rooms" => await _inner.GetAsync<RoomStorageModel>(collectionName, id),
            "bookings" => await _inner.GetAsync<BookingStorageModel>(collectionName, id),
            _ => null
        };
    }
}
