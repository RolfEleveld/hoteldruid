using System.Collections.Concurrent;

namespace HotelDruid.Api.Services;

/// <summary>
/// Versioned UTF-8 JSON cache for warm list GETs. Entries stay until a tagged write,
/// import, or replication invalidates them. There is no time-to-live.
/// </summary>
public sealed class ListPayloadCache : IListPayloadCache
{
    private readonly ConcurrentDictionary<string, CacheEntry> _entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _versions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _keyLocks = new(StringComparer.Ordinal);
    private readonly ILogger<ListPayloadCache>? _logger;

    public ListPayloadCache(ILogger<ListPayloadCache>? logger = null)
    {
        _logger = logger;
    }

    public async Task<byte[]> GetOrCreateAsync(string key, IReadOnlyCollection<string> tags, Func<Task<byte[]>> factory)
    {
        if (TryGetFresh(key, tags, out var hit))
            return hit;

        var gate = _keyLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (TryGetFresh(key, tags, out hit))
                return hit;

            for (var attempt = 0; attempt < 3; attempt++)
            {
                var started = CaptureVersions(tags);
                var payload = await factory();
                if (VersionsMatch(tags, started))
                {
                    _entries[key] = new CacheEntry(payload, started);
                    return payload;
                }
            }

            return await factory();
        }
        finally
        {
            gate.Release();
        }
    }

    public void InvalidateTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return;

        _versions.AddOrUpdate(tag, 1, (_, version) => version + 1);
        foreach (var pair in _entries)
        {
            if (pair.Value.Versions.ContainsKey(tag))
                _entries.TryRemove(pair.Key, out _);
        }

        _logger?.LogDebug("List payload cache invalidated by tag: {Tag}", tag);
    }

    public void Clear()
    {
        _entries.Clear();
        _logger?.LogDebug("List payload cache cleared");
    }

    private bool TryGetFresh(string key, IReadOnlyCollection<string> tags, out byte[] payload)
    {
        if (_entries.TryGetValue(key, out var hit) && VersionsMatch(tags, hit.Versions))
        {
            payload = hit.Payload;
            return true;
        }

        payload = null!;
        return false;
    }

    private Dictionary<string, long> CaptureVersions(IReadOnlyCollection<string> tags)
    {
        var versions = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags)
            versions[tag] = _versions.GetOrAdd(tag, 0);
        return versions;
    }

    private bool VersionsMatch(IReadOnlyCollection<string> tags, IReadOnlyDictionary<string, long> captured)
    {
        foreach (var tag in tags)
        {
            var current = _versions.GetOrAdd(tag, 0);
            if (!captured.TryGetValue(tag, out var seen) || seen != current)
                return false;
        }

        return true;
    }

    private sealed record CacheEntry(byte[] Payload, IReadOnlyDictionary<string, long> Versions);
}
