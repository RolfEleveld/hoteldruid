namespace HotelDruid.Api.Services;

/// <summary>
/// Caches UTF-8 JSON list payloads until a tagged collection or the ledger changes.
/// </summary>
public interface IListPayloadCache
{
    Task<byte[]> GetOrCreateAsync(string key, IReadOnlyCollection<string> tags, Func<Task<byte[]>> factory);
    void InvalidateTag(string tag);
    void Clear();
}
