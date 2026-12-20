namespace HotelDruid.Api.Services;

/// <summary>
/// Read-only access to warmed desk collections. Returned documents are the cached
/// instances and must not be mutated.
/// </summary>
public interface IIndexedReadStore
{
    bool Indexes(string collectionName);

    Task<IReadOnlyList<IndexedDocument<T>>> ListIndexedAsync<T>(string collectionName) where T : class;

    Task<T?> PeekAsync<T>(string collectionName, string id) where T : class;
}

public readonly record struct IndexedDocument<T>(string IndexKey, string Id, T Document) where T : class;
